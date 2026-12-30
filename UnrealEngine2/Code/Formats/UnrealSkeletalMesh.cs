using System;
using System.Buffers.Binary;
using System.IO;
using System.Text;

namespace UnrealEngine2.Formats;

internal sealed record UnrealSkeletalMesh( Vector3 Scale, Vector3 Origin, (int Pitch, int Yaw, int Roll) Rotation, float LodModelScale, float LodStrength,
	int[] Textures, int[] MaterialSlots, UnrealSkeletalMesh.Bone[] Bones, int Animation, UnrealSkeletalMesh.Attachment[] Attachments, UnrealSkeletalMesh.Lod[] Levels )
{
	internal readonly record struct Bone( string Name, int Parent, Vector3 Position, Rotation Rotation );
	internal readonly record struct Attachment( string Alias, string Bone, Vector3 Origin, Vector3 XAxis, Vector3 YAxis, Vector3 ZAxis );
	internal readonly record struct RenderSection( int Material, int FirstFace, int FaceCount, int Bone, int MinVertex, int MaxVertex );
	internal readonly record struct BioVertex( Vector3 Position, Vector3 Normal, Vector2 Uv,
		byte Bone0, byte Bone1, byte Bone2, byte Bone3, byte Weight0, byte Weight1, byte Weight2, byte Weight3 );
	internal sealed record Lod( byte[] SkinStream, byte[] SkinPoints, int SoftWedges, RenderSection[] SoftSections, byte[] SoftIndices,
		RenderSection[] RigidSections, byte[] RigidIndices, byte[] RigidVertices, float DistanceFactor, float Hysteresis,
		BioVertex[] BioVertices = null );

	public static UnrealSkeletalMesh Read( Stream stream, UnrealPackage package, UnrealPackage.Export export )
	{
		using var r = new ExportReader( stream, package, export );
		while ( r.ReadTag( out var tag ) ) stream.Position = tag.End;
		if ( package.IsBioshock ) return ReadBioshock( r, stream, package );
		r.Skip( 41 ); // Primitive bounds.
		r.ReadInt32(); // LOD mesh version.
		r.ReadInt32(); // Legacy vertex count.
		r.SkipArray( 4 );
		var textures = r.ReadArray( 1, r.ReadIndex );
		var scale = r.ReadVector();
		var origin = r.ReadVector();
		var rotation = (r.ReadInt32(), r.ReadInt32(), r.ReadInt32());
		r.SkipArray( 2 ); // Progressive mesh face levels, faces, wedge collapses and wedges.
		r.SkipArray( 8 );
		r.SkipArray( 2 );
		r.SkipArray( 10 );
		var materials = r.ReadArray( 8, () => { r.ReadUInt32(); return r.ReadInt32(); } );
		float lodModelScale = r.ReadSingle();
		r.Skip( 4 ); // Progressive mesh hysteresis.
		float lodStrength = r.ReadSingle();
		r.Skip( 12 ); // Minimum vertices, morph rate and depth offset.
		r.SkipArray( 12 );
		var bones = r.ReadArray( 57, ReadBone );
		int animation = r.ReadIndex();
		r.ReadInt32(); // Skeletal depth.
		int weightGroups = r.ReadIndex();
		if ( weightGroups < 0 ) throw new InvalidDataException( "Invalid legacy weight count." );
		for ( int i = 0; i < weightGroups; i++ ) { r.SkipArray( 4 ); r.Skip( 4 ); }
		r.SkipArray( 4 );
		var aliases = r.ReadArray( 1, r.ReadObjectName );
		var attachmentBones = r.ReadArray( 1, r.ReadObjectName );
		int frame = 0;
		if ( aliases.Length != attachmentBones.Length ) throw new InvalidDataException( "Mismatched attachment names." );
		var attachments = r.ReadArray( 48, () =>
		{
			if ( frame >= aliases.Length ) throw new InvalidDataException( "Missing attachment name." );
			var attachment = new Attachment( aliases[frame], attachmentBones[frame], r.ReadVector(), r.ReadVector(), r.ReadVector(), r.ReadVector() );
			frame++;
			return attachment;
		} );
		if ( frame != aliases.Length ) throw new InvalidDataException( "Missing attachment frame." );
		var levels = r.ReadArray( 1, ReadLevel );
		return new( scale, origin, rotation, lodModelScale, lodStrength, textures, materials, bones, animation, attachments, levels );

		Bone ReadBone()
		{
			var name = r.ReadObjectName();
			r.ReadUInt32(); // Flags.
			var orientation = r.ReadRotation();
			var position = r.ReadVector();
			r.Skip( 20 ); // Bone length, size and child count.
			return new( name, r.ReadInt32(), position, orientation );
		}

		Lod ReadLevel()
		{
			var skinStream = r.ReadBlock( 4 );
			var skinPoints = r.ReadBlock( 16 );
			int softWedges = r.ReadInt32();
			var softSections = r.ReadArray( 18, ReadSection );
			var rigidSections = r.ReadArray( 18, ReadSection );
			var softIndices = r.ReadBlock( 2 );
			r.Skip( 4 );
			var rigidIndices = r.ReadBlock( 2 );
			r.Skip( 16 ); // Index revision and rigid vertex stream header.
			var rigidVertices = r.ReadBlock( 32 );

			// The runtime buffers already contain the weights, UVs, faces and positions.
			// Seek past the editor copies, which can also be empty in cooked packages.
			r.SkipLazyArray( 8 );
			r.SkipLazyArray( 10 );
			r.SkipLazyArray( 8 );
			r.SkipLazyArray( 12 );
			float distance = r.ReadSingle(), hysteresis = r.ReadSingle();
			r.Skip( 16 );
			return new( skinStream, skinPoints, softWedges, softSections, softIndices, rigidSections, rigidIndices, rigidVertices, distance, hysteresis );
		}

		RenderSection ReadSection()
		{
			int material = r.ReadUInt16();
			r.ReadUInt16(); // First skin-stream index.
			int minVertex = r.ReadUInt16(), maxVertex = r.ReadUInt16();
			r.ReadUInt16(); // Skin-stream index count.
			int bone = r.ReadUInt16();
			r.Skip( 2 );
			return new( material, r.ReadUInt16(), r.ReadUInt16(), bone, minVertex, maxVertex );
		}
	}

	static UnrealSkeletalMesh ReadBioshock( ExportReader r, Stream stream, UnrealPackage package )
	{
		r.Skip( 41 ); // Primitive bounding box and sphere.
		int version = ReadBioshockVersion( r );
		var textures = r.ReadArray( 1, r.ReadIndex );
		var scale = r.ReadVector();
		var origin = r.ReadVector();
		var rotation = (r.ReadInt32(), r.ReadInt32(), r.ReadInt32());
		r.Skip( 16 ); // Scale/origin helpers and flags.
		var inlineBones = r.ReadArray( 61, () => ReadBioshockBone( r, package ) );
		r.ReadIndex(); // Animation.
		r.Skip( 4 ); // Skeletal depth.
		var aliases = r.ReadArray( 5, () => ReadBioshockName( r, package ) );
		var attachmentBones = r.ReadArray( 5, () => ReadBioshockName( r, package ) );
		if ( aliases.Length != attachmentBones.Length ) throw new InvalidDataException( "Mismatched BioShock attachment names." );
		int frame = 0;
		var attachments = r.ReadArray( 48, () =>
		{
			if ( frame >= aliases.Length ) throw new InvalidDataException( "Missing BioShock attachment name." );
			var attachment = new Attachment( aliases[frame], attachmentBones[frame], r.ReadVector(), r.ReadVector(), r.ReadVector(), r.ReadVector() );
			frame++;
			return attachment;
		} );
		if ( frame != aliases.Length ) throw new InvalidDataException( "Missing BioShock attachment frame." );

		var rawLevels = r.ReadArray( 1, () => ReadBioshockLevel( r, stream ) );
		r.ReadIndex(); // fCC.
		for ( int i = 0; i < 10; i++ ) SkipBioshockLazyArray( r, stream );
		r.ReadInt32(); // f68.

		int unknown104 = ReadBioshockCount( r );
		for ( int i = 0; i < unknown104; i++ )
		{
			ReadBioshockName( r, package );
			r.Skip( 16 );
			int fieldVersion = ReadBioshockVersion( r );
			r.ReadByte();
			if ( fieldVersion >= 1 ) r.ReadIndex();
		}
		int unknown110 = ReadBioshockCount( r );
		for ( int i = 0; i < unknown110; i++ )
		{
			ReadBioshockName( r, package );
			r.Skip( 24 );
			int fieldVersion = ReadBioshockVersion( r );
			r.ReadByte();
			if ( fieldVersion >= 1 ) r.ReadIndex();
		}
		int unknown128 = ReadBioshockCount( r );
		for ( int i = 0; i < unknown128; i++ ) r.ReadIndex();
		int unknown11C = ReadBioshockCount( r );
		for ( int i = 0; i < unknown11C; i++ )
		{
			ReadBioshockName( r, package );
			r.Skip( 12 );
			r.ReadIndex();
			int fieldVersion = ReadBioshockVersion( r );
			r.ReadByte();
			if ( fieldVersion >= 1 ) r.ReadIndex();
		}
		r.ReadIndex(); // HkMeshProxy.
		if ( version <= 5 )
		{
			int dropCount = ReadBioshockCount( r );
			for ( int i = 0; i < dropCount; i++ ) ReadBioshockName( r, package );
		}
		int[] havokObjects = [];
		if ( version >= 4 ) havokObjects = r.ReadArray( 1, r.ReadIndex );
		if ( version >= 5 )
		{
			int boneVectors = ReadBioshockCount( r );
			if ( (long)boneVectors * 12 > r.End - stream.Position )
				throw new InvalidDataException( "Invalid BioShock bone vector array." );
			r.Skip( (long)boneVectors * 12 );
		}
		if ( version >= 7 )
		{
			int extraNames = ReadBioshockCount( r );
			for ( int i = 0; i < extraNames; i++ ) ReadBioshockName( r, package );
		}

		var bones = inlineBones;
		if ( bones.Length == 0 )
		{
			foreach ( int reference in havokObjects )
			{
				if ( reference <= 0 || reference > package.Exports.Length ) continue;
				var wrapper = package.Exports[reference - 1];
				if ( package.ClassName( wrapper ) != "AnimationPackageWrapper" ) continue;
				bones = ReadBioshockSkeleton( stream, package, wrapper );
				break;
			}
			if ( bones.Length == 0 ) throw new InvalidDataException( "BioShock skeletal mesh has no skeleton." );
		}
		if ( bones.Length > 256 ) throw new InvalidDataException( "BioShock skeleton exceeds 256 bones." );

		var levels = new Lod[rawLevels.Length];
		for ( int i = 0; i < levels.Length; i++ ) levels[i] = rawLevels[i].ToLod( bones.Length );
		var materialSlots = new int[textures.Length];
		for ( int i = 0; i < materialSlots.Length; i++ ) materialSlots[i] = i;
		// BioShock animations live in Havok packages; the mesh only references its skeleton.
		return new( scale, origin, rotation, 1f, 0f, textures, materialSlots, bones, 0, attachments, levels );
	}

	static int ReadBioshockVersion( ExportReader r )
	{
		int check = r.ReadInt32();
		if ( check == 3 ) { r.ReadInt32(); return r.ReadInt32(); }
		if ( check == 4 ) return r.ReadInt32();
		throw new InvalidDataException( $"Unexpected BioShock object header {check}." );
	}

	static int ReadBioshockCount( ExportReader r )
	{
		int count = r.ReadIndex();
		if ( count < 0 ) throw new InvalidDataException( "Invalid BioShock array count." );
		return count;
	}

	static string ReadBioshockName( ExportReader r, UnrealPackage package )
	{
		int index = r.ReadIndex();
		int number = r.ReadInt32();
		if ( (uint)index >= package.Names.Length || number < 0 || number > 1 << 20 )
			throw new InvalidDataException( "Invalid BioShock name." );
		string name = package.Names[index];
		return number == 0 ? name : string.Concat( name, (number - 1).ToString() );
	}

	static Bone ReadBioshockBone( ExportReader r, UnrealPackage package )
	{
		var name = ReadBioshockName( r, package );
		r.ReadUInt32(); // Flags.
		var orientation = r.ReadRotation();
		var position = r.ReadVector();
		r.Skip( 20 ); // Bone length, size and child count.
		return new( name, r.ReadInt32(), position, orientation );
	}

	static void SkipBioshockLazyArray( ExportReader r, Stream stream )
	{
		int skip = r.ReadInt32();
		r.ReadInt32();
		r.ReadInt32();
		int count = r.ReadIndex();
		if ( count < 0 || skip < stream.Position || skip > r.End )
			throw new InvalidDataException( "Invalid BioShock lazy array." );
		stream.Position = skip;
	}

	static RawBioshockLevel ReadBioshockLevel( ExportReader r, Stream stream )
	{
		int version = ReadBioshockVersion( r );
		if ( version >= 4 ) throw new InvalidDataException( "BioShock 2 skeletal LODs are not supported." );
		var sections = r.ReadArray( 18, () =>
		{
			int material = r.ReadUInt16();
			r.ReadUInt16();
			int minVertex = r.ReadUInt16();
			int maxVertex = r.ReadUInt16();
			r.ReadUInt16();
			int bone = r.ReadUInt16();
			r.ReadUInt16();
			int firstFace = r.ReadUInt16();
			int faceCount = r.ReadUInt16();
			return new RawBioshockSection( material, minVertex, maxVertex, bone, firstFace, faceCount );
		} );
		var localBones = r.ReadArray( 2, r.ReadInt16 );
		var indices = r.ReadBlock( 2 );
		r.ReadInt32(); // Index revision.
		var softVertices = r.ReadBlock( 64 );
		var rigidVertices = r.ReadBlock( 57 );
		r.Skip( 24 );
		if ( version >= 1 ) r.Skip( 4 );
		if ( version >= 3 )
		{
			int groups = ReadBioshockCount( r );
			for ( int i = 0; i < groups; i++ )
				for ( int j = 0; j < 8; j++ )
				{
					int count = ReadBioshockCount( r );
					if ( (long)count * 2 > r.End - stream.Position )
						throw new InvalidDataException( "Invalid BioShock LOD bone array." );
					r.Skip( (long)count * 2 );
				}
		}
		for ( int i = 0; i < 5; i++ ) SkipBioshockLazyArray( r, stream );
		return new( sections, localBones, indices, softVertices, rigidVertices );
	}

	static Bone[] ReadBioshockSkeleton( Stream stream, UnrealPackage package, UnrealPackage.Export wrapper )
	{
		long saved = stream.Position;
		try
		{
			using var reader = new ExportReader( stream, package, wrapper );
			while ( reader.ReadTag( out var tag ) ) stream.Position = tag.End;
			ReadBioshockVersion( reader ); // Wrapper header version.
			int length = reader.ReadIndex();
			if ( length <= 0 || length > reader.End - stream.Position )
				throw new InvalidDataException( "Invalid BioShock Havok data." );
			var data = new byte[length];
			stream.ReadExactly( data );
			return ParseHavokSkeleton( data );
		}
		finally { stream.Position = saved; }
	}

	static Bone[] ParseHavokSkeleton( byte[] data )
	{
		const int headerSize = 64, sectionSize = 48;
		if ( data.Length < headerSize ) throw new InvalidDataException( "Truncated BioShock Havok packfile." );
		if ( BinaryPrimitives.ReadUInt32LittleEndian( data ) != 0x57e0e057u || BinaryPrimitives.ReadUInt32LittleEndian( data.AsSpan( 4 ) ) != 0x10c0c010u )
			throw new InvalidDataException( "Invalid BioShock Havok packfile magic." );
		int sectionCount = ReadInt32( data, 20 );
		int contentsSection = ReadInt32( data, 24 );
		int contentsOffset = ReadInt32( data, 28 );
		if ( sectionCount <= 0 || sectionCount > 64 || contentsSection < 0 || contentsSection >= sectionCount
			|| (long)headerSize + (long)sectionCount * sectionSize > data.Length )
			throw new InvalidDataException( "Invalid BioShock Havok section table." );

		var sections = new HavokSection[sectionCount];
		for ( int i = 0; i < sectionCount; i++ )
		{
			int offset = headerSize + i * sectionSize + 20;
			int absoluteStart = ReadInt32( data, offset );
			int localFixups = ReadInt32( data, offset + 4 );
			int globalFixups = ReadInt32( data, offset + 8 );
			int virtualFixups = ReadInt32( data, offset + 12 );
			int exports = ReadInt32( data, offset + 16 );
			int imports = ReadInt32( data, offset + 20 );
			int end = ReadInt32( data, offset + 24 );
			if ( absoluteStart < 0 || end < 0 || absoluteStart > data.Length || (long)absoluteStart + end > data.Length
				|| localFixups < 0 || globalFixups < localFixups || virtualFixups < globalFixups
				|| exports < virtualFixups || imports < exports || end < imports )
				throw new InvalidDataException( "Invalid BioShock Havok section header." );
			sections[i] = new( absoluteStart, localFixups, globalFixups, virtualFixups, exports, imports, end );
		}

		foreach ( var section in sections )
		{
			long position = (long)section.AbsoluteStart + section.LocalFixups;
			long localEnd = (long)section.AbsoluteStart + section.GlobalFixups;
			while ( position + 8 <= localEnd )
			{
				int from = ReadInt32( data, (int)position );
				int to = ReadInt32( data, (int)position + 4 );
				position += 8;
				if ( from == -1 ) continue;
				long write = (long)section.AbsoluteStart + from;
				long target = (long)section.AbsoluteStart + to;
				if ( write < 0 || write + 4 > data.Length || target < 0 || target > data.Length )
					throw new InvalidDataException( "Invalid BioShock Havok local fixup." );
				BinaryPrimitives.WriteUInt32LittleEndian( data.AsSpan( (int)write ), (uint)target );
			}
			position = (long)section.AbsoluteStart + section.GlobalFixups;
			long globalEnd = (long)section.AbsoluteStart + section.VirtualFixups;
			while ( position + 12 <= globalEnd )
			{
				int from = ReadInt32( data, (int)position );
				int targetSection = ReadInt32( data, (int)position + 4 );
				int to = ReadInt32( data, (int)position + 8 );
				position += 12;
				if ( from == -1 ) continue;
				if ( targetSection < 0 || targetSection >= sectionCount )
					throw new InvalidDataException( "Invalid BioShock Havok global fixup section." );
				long write = (long)section.AbsoluteStart + from;
				long target = (long)sections[targetSection].AbsoluteStart + to;
				if ( write < 0 || write + 4 > data.Length || target < 0 || target > data.Length )
					throw new InvalidDataException( "Invalid BioShock Havok global fixup." );
				BinaryPrimitives.WriteUInt32LittleEndian( data.AsSpan( (int)write ), (uint)target );
			}
		}

		int contents = sections[contentsSection].AbsoluteStart + contentsOffset;
		if ( contents < 0 || contents + 4 > data.Length ) throw new InvalidDataException( "Invalid BioShock Havok contents." );
		int skeleton = ReadInt32( data, contents );
		if ( skeleton < 0 || skeleton + 48 > data.Length ) throw new InvalidDataException( "Invalid BioShock Havok skeleton." );
		int parentArray = ReadInt32( data, skeleton + 12 );
		int boneCount = ReadInt32( data, skeleton + 16 );
		int boneArray = ReadInt32( data, skeleton + 24 );
		int boneCount2 = ReadInt32( data, skeleton + 28 );
		int poseArray = ReadInt32( data, skeleton + 36 );
		int poseCount = ReadInt32( data, skeleton + 40 );
		if ( boneCount <= 0 || boneCount > 4096 || boneCount2 != boneCount || poseCount != boneCount )
			throw new InvalidDataException( "Invalid BioShock Havok skeleton counts." );
		if ( parentArray < 0 || (long)parentArray + (long)boneCount * 2 > data.Length
			|| boneArray < 0 || (long)boneArray + (long)boneCount * 8 > data.Length
			|| poseArray < 0 || (long)poseArray + (long)boneCount * 48 > data.Length )
			throw new InvalidDataException( "BioShock Havok skeleton exceeds its packfile." );

		var bones = new Bone[boneCount];
		for ( int i = 0; i < boneCount; i++ )
		{
			int parent = BinaryPrimitives.ReadInt16LittleEndian( data.AsSpan( parentArray + i * 2 ) );
			if ( parent < -1 || parent >= i ) throw new InvalidDataException( "Invalid BioShock Havok bone parent." );
			string name = ReadNullString( data, ReadInt32( data, boneArray + i * 8 ) );
			int pose = poseArray + i * 48;
			var position = new Vector3( ReadSingle( data, pose ), ReadSingle( data, pose + 4 ), ReadSingle( data, pose + 8 ) );
			var rotation = new Rotation( ReadSingle( data, pose + 16 ), ReadSingle( data, pose + 20 ),
				ReadSingle( data, pose + 24 ), -ReadSingle( data, pose + 28 ) );
			bones[i] = new( name, parent, position, rotation );
		}
		return bones;
	}

	static string ReadNullString( byte[] data, int offset )
	{
		if ( offset <= 0 || offset >= data.Length ) throw new InvalidDataException( "Invalid BioShock Havok string pointer." );
		int end = Array.IndexOf( data, (byte)0, offset );
		if ( end < 0 || end - offset > 256 ) throw new InvalidDataException( "Invalid BioShock Havok string." );
		return Encoding.ASCII.GetString( data, offset, end - offset );
	}

	static int ReadInt32( byte[] data, int offset )
	{
		if ( offset < 0 || offset + 4 > data.Length ) throw new InvalidDataException( "BioShock Havok read exceeds packfile." );
		return BinaryPrimitives.ReadInt32LittleEndian( data.AsSpan( offset ) );
	}

	static float ReadSingle( byte[] data, int offset )
	{
		if ( offset < 0 || offset + 4 > data.Length ) throw new InvalidDataException( "BioShock Havok read exceeds packfile." );
		return BinaryPrimitives.ReadSingleLittleEndian( data.AsSpan( offset ) );
	}

	readonly record struct RawBioshockSection( int Material, int MinVertex, int MaxVertex, int Bone, int FirstFace, int FaceCount );
	readonly record struct RawBioshockLevel( RawBioshockSection[] Sections, short[] LocalBones, byte[] Indices, byte[] SoftVertices, byte[] RigidVertices )
	{
		public Lod ToLod( int skeletonBones )
		{
			var localBones = LocalBones;
			int softCount = SoftVertices.Length / 64;
			int rigidCount = RigidVertices.Length / 57;
			int vertexCount = rigidCount + softCount;
			var vertices = new BioVertex[vertexCount];
			int vertex = 0;
			for ( int i = 0; i < rigidCount; i++, vertex++ )
			{
				int offset = i * 57;
				var position = new Vector3( ReadSingle( RigidVertices, offset ), ReadSingle( RigidVertices, offset + 4 ), ReadSingle( RigidVertices, offset + 8 ) );
				var normal = new Vector3( ReadSingle( RigidVertices, offset + 36 ), ReadSingle( RigidVertices, offset + 40 ), ReadSingle( RigidVertices, offset + 44 ) );
				var uv = new Vector2( ReadSingle( RigidVertices, offset + 48 ), ReadSingle( RigidVertices, offset + 52 ) );
				int bone = MapBone( RigidVertices[offset + 56], skeletonBones );
				vertices[vertex] = new( position, normal, uv, (byte)bone, 0, 0, 0, 255, 0, 0, 0 );
			}
			for ( int i = 0; i < softCount; i++, vertex++ )
			{
				int offset = i * 64;
				var position = new Vector3( ReadSingle( SoftVertices, offset ), ReadSingle( SoftVertices, offset + 4 ), ReadSingle( SoftVertices, offset + 8 ) );
				var normal = new Vector3( ReadSingle( SoftVertices, offset + 36 ), ReadSingle( SoftVertices, offset + 40 ), ReadSingle( SoftVertices, offset + 44 ) );
				var uv = new Vector2( ReadSingle( SoftVertices, offset + 48 ), ReadSingle( SoftVertices, offset + 52 ) );
				Span<byte> bones = stackalloc byte[4];
				Span<byte> weights = stackalloc byte[4];
				for ( int j = 0; j < 4; j++ )
				{
					byte local = SoftVertices[offset + 56 + j * 2];
					byte weight = SoftVertices[offset + 57 + j * 2];
					if ( weight == 0 ) continue;
					bones[j] = (byte)MapBone( local, skeletonBones );
					weights[j] = weight;
				}
				vertices[vertex] = new( position, normal, uv, bones[0], bones[1], bones[2], bones[3], weights[0], weights[1], weights[2], weights[3] );
			}

			int indexCount = Indices.Length / 2;
			var sections = new RenderSection[Sections.Length];
			for ( int i = 0; i < Sections.Length; i++ )
			{
				var source = Sections[i];
				int firstFace = source.FirstFace;
				int available = Math.Max( 0, indexCount - firstFace * 3 ) / 3;
				int faceCount = Math.Min( source.FaceCount, available );
				if ( faceCount > 0 )
				{
					if ( source.MinVertex > source.MaxVertex || source.MaxVertex >= vertexCount )
						throw new InvalidDataException( "BioShock skeletal section exceeds its vertices." );
					for ( int j = firstFace * 3; j < (firstFace + faceCount) * 3; j++ )
					{
						int index = BinaryPrimitives.ReadUInt16LittleEndian( Indices.AsSpan( j * 2 ) );
						if ( index < source.MinVertex || index > source.MaxVertex )
							throw new InvalidDataException( "Invalid BioShock skeletal section vertex index." );
					}
				}
				sections[i] = new( source.Material, firstFace, faceCount, source.Bone, source.MinVertex, source.MaxVertex );
			}
			return new Lod( [], [], vertexCount, sections, Indices, [], [], [], 0, 0, vertices );

			int MapBone( int localIndex, int count )
			{
				if ( (uint)localIndex >= localBones.Length ) throw new InvalidDataException( "Invalid BioShock skeletal bone index." );
				int bone = localBones[localIndex];
				if ( (uint)bone >= (uint)count || bone >= 256 ) throw new InvalidDataException( "Invalid BioShock skeletal bone mapping." );
				return bone;
			}
		}
	}

	readonly record struct HavokSection( int AbsoluteStart, int LocalFixups, int GlobalFixups, int VirtualFixups, int Exports, int Imports, int End );
}
