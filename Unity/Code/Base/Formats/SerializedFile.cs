using System.Buffers.Binary;

namespace Unity;

internal enum ClassId
{
	GameObject = 1,
	Transform = 4,
	Material = 21,
	MeshRenderer = 23,
	Texture2D = 28,
	MeshFilter = 33,
	Mesh = 43,
	Rigidbody = 54,
	MeshCollider = 64,
	BoxCollider = 65,
	AudioSource = 82,
	AudioClip = 83,
	Cubemap = 89,
	AnimatorController = 91,
	ScriptMapper = 94,
	Animator = 95,
	RenderSettings = 104,
	Light = 108,
	MonoBehaviour = 114,
	PlayerSettings = 129,
	SphereCollider = 135,
	CapsuleCollider = 136,
	SkinnedMeshRenderer = 137,
	BuildSettings = 141,
	ConfigurableJoint = 153,
	LODGroup = 205,
	ReflectionProbe = 215
}

/// <summary>An object in one of the game's serialized files. Null references have no file.</summary>
internal readonly record struct ObjectRef( SerializedFile File, long Id )
{
	public bool IsNull => File is null;
	public ClassId Class => File is not null && File.Objects.TryGetValue( Id, out var info ) ? info.Class : default;

	public ObjectReader Open() => File.Open( Id );

	/// <summary>Most assets start with their name.</summary>
	public string Name => File.Header( Id ).String();
}

/// <summary>
/// A Unity asset or level file: a table of typed objects that reference each other, and objects in other files, by id.
/// </summary>
internal sealed class SerializedFile( UnityData game, string name )
{
	internal readonly record struct ObjectInfo( long Offset, int Size, ClassId Class );

	public string Name => name;
	readonly Lazy<Directory> directory = new( () => new( game.Open( name ) ) );
	public Dictionary<long, ObjectInfo> Objects => directory.Value.Objects;

	// Unity 2022, little-endian serialized file format 22. The directory precedes all object data.
	sealed class Directory
	{
		public readonly Dictionary<long, ObjectInfo> Objects;
		public readonly string[] Externals;
		public readonly Stream Stream;
		public readonly Dictionary<ClassId, (long Offset, int Length)> Ranges = [];

		public Directory( Stream stream )
		{
			Stream = stream;
			Span<byte> header = stackalloc byte[48];
			stream.ReadExactly( header );
			if ( BinaryPrimitives.ReadInt32BigEndian( header[8..] ) != 22 || header[16] != 0 )
				throw new NotSupportedException( "Expected a little-endian Unity 22 serialized file." );
			int size = BinaryPrimitives.ReadInt32BigEndian( header[20..] );
			long start = BinaryPrimitives.ReadInt64BigEndian( header[32..] );
			long fileSize = stream.Length;
			if ( size < 0 || size > start - header.Length || start > fileSize )
				throw new InvalidDataException( "Invalid Unity file directory." );
			var data = new byte[size];
			stream.ReadExactly( data );
			var reader = new ObjectReader( null, data, 0, size );
			reader.CString();
			reader.Skip( 4 ); // platform
			bool trees = reader.Bool();
			var classes = new ClassId[reader.Count( 23 )];
			for ( int i = 0; i < classes.Length; i++ )
			{
				classes[i] = (ClassId)reader.Int32();
				reader.Skip( classes[i] == ClassId.MonoBehaviour ? 35 : 19 ); // flags, optional script id, type hash
				if ( !trees ) continue;
				reader.Skip( checked(reader.Int32() * 32 + reader.Int32()) );
				reader.SkipArray( 4 );
			}

			int count = reader.Count( 24 );
			Objects = new( count );
			var ranges = new Dictionary<ClassId, (long Start, long End)>();
			reader.Align();
			for ( int i = 0; i < count; i++ )
			{
				long id = reader.Int64(), offset = checked(start + reader.Int64());
				int length = reader.Int32();
				if ( length < 0 || offset < start || offset > fileSize - length )
					throw new InvalidDataException( $"Invalid range for Unity object {id}." );
				var type = classes[reader.Int32()];
				Objects.Add( id, new( offset, length, type ) );
				if ( type is not (ClassId.GameObject or ClassId.Transform or ClassId.MeshFilter or ClassId.MeshRenderer
					or ClassId.Rigidbody or ClassId.Animator or ClassId.LODGroup) ) continue;
				if ( ranges.TryGetValue( type, out var range ) && range.End + 16 >= offset && offset >= range.End )
					ranges[type] = (range.Start, offset + length);
				else
					ranges[type] = (offset, offset + length);
			}

			// Unity groups component links by type. Coalesce only contiguous runs when walking a level.
			foreach ( var (type, range) in ranges )
				if ( range.End - range.Start is >= 4096 and <= 8388608 )
					Ranges[type] = (range.Start, (int)(range.End - range.Start));

			reader.SkipArray( 12 ); // script references
			Externals = new string[reader.Count( 22 )];
			for ( int i = 0; i < Externals.Length; i++ )
			{
				reader.CString();
				reader.Skip( 20 );
				Externals[i] = reader.CString();
			}
		}
	}

	public IEnumerable<ObjectRef> All( ClassId type )
	{
		foreach ( var (id, info) in Objects )
			if ( info.Class == type ) yield return new( this, id );
	}

	public ObjectRef Resolve( int file, long id )
	{
		if ( id == 0 ) return default;
		var externals = directory.Value.Externals;
		var target = file == 0 ? this : (uint)(file - 1) < (uint)externals.Length ? game.File( externals[file - 1] ) : null;
		return target is not null && target.Objects.ContainsKey( id ) ? new( target, id ) : default;
	}

	public bool HasTriangles( long id )
	{
		var header = Header( id );
		header.SkipBytes();
		int count = header.Int32();
		if ( count == 0 ) return false;
		// Only a single-submesh header fits in the fixed prefix for every name length.
		if ( count > 1 ) return true;
		header.Skip( 4 );
		return header.Int32() > 0 && header.Int32() == 0;
	}

	public ObjectReader Header( long id )
	{
		var reader = Open( id, 128 );
		int length = BinaryPrimitives.ReadInt32LittleEndian( reader.RemainingData );
		if ( length is >= 0 and <= 104 ) return reader;
		if ( length < 0 ) throw new InvalidDataException( "Invalid Unity name length." );
		return Open( id, checked(((length + 7) & ~3) + 20) );
	}

	Dictionary<ClassId, byte[]> links;

	public IDisposable Scan()
	{
		lock ( directory.Value.Stream ) links = [];
		return new ScanScope( this );
	}

	sealed class ScanScope( SerializedFile file ) : IDisposable
	{
		public void Dispose()
		{
			lock ( file.directory.Value.Stream ) file.links = null;
		}
	}

	public ObjectReader Open( long id, int limit = int.MaxValue )
	{
		var info = Objects[id];
		var stream = directory.Value.Stream;
		lock ( stream )
		{
			if ( links is not null && directory.Value.Ranges.TryGetValue( info.Class, out var range )
				&& info.Offset >= range.Offset && info.Offset + info.Size <= range.Offset + range.Length )
			{
				if ( !links.TryGetValue( info.Class, out var block ) )
				{
					stream.Position = range.Offset;
					block = new byte[range.Length];
					stream.ReadExactly( block );
					links.Add( info.Class, block );
				}
				return new( this, block, (int)(info.Offset - range.Offset), info.Size );
			}
			var data = new byte[Math.Min( info.Size, limit )];
			stream.Position = info.Offset;
			stream.ReadExactly( data );
			return new( this, data, 0, data.Length );
		}
	}
}
