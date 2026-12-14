namespace Cyberpunk2077.Red;

// RED4 omits fields holding their class default, so callers must supply defaults for missing fields. Field values are:
// bool, sbyte, byte, short, ushort, int, uint, long, ulong, float, double for the matching primitives;
// ulong for CRUID, CRUIDRef and TweakDBID; a 16-byte byte[] for CGUID
// string for String, CName, NodeRef and enum values (the enumerator name)
// a "LocalizationString" RedObject with id (ulong) and value (string)
// string[] for bitfields (the set flag names)
// RedObject for inline structs and classes, and for handle/whandle targets (null for an empty handle)
// IReadOnlyList<T> of object for array, static and fixed arrays; ReadOnlyMemory<T>
// of byte, a view of the file, when their elements are Uint8 or Int8
// RedResourceRef for rRef and raRef
// RedBuffer for DataBuffer, SharedDataBuffer and serializationDeferredDataBuffer
// RedVariant for Variant
// byte[] holding the raw serialized value for anything else that could be skipped
// byte[] under $native for data a class serializes after its properties, when not decoded
internal sealed class RedObject( string type )
{
	public string Type { get; } = type;

	public Dictionary<string, object> Fields { get; } = new( StringComparer.Ordinal );

	public object this[string name] => Fields.GetValueOrDefault( name );

	public bool Has( string name ) => Fields.ContainsKey( name );

	public T Get<T>( string name ) => Fields.TryGetValue( name, out var value ) && value is T typed ? typed : default;

	public RedObject Object( string name ) => Get<RedObject>( name );

	public string String( string name ) => Get<string>( name );

	public RedResourceRef Ref( string name ) => Get<RedResourceRef>( name );

	public RedBuffer Buffer( string name ) => Get<RedBuffer>( name );

	public IReadOnlyList<object> Array( string name ) => Get<IReadOnlyList<object>>( name ) ?? [];

	public ReadOnlySpan<byte> Bytes( string name ) => Get<ReadOnlyMemory<byte>>( name ).Span;

	public IEnumerable<RedObject> Objects( string name ) => Array( name ).OfType<RedObject>();

	public bool Bool( string name, bool fallback = false ) => Fields.TryGetValue( name, out var value ) && value is bool b ? b : fallback;

	public long Integer( string name, long fallback = 0 ) => Fields.GetValueOrDefault( name ) switch
	{
		sbyte v => v,
		byte v => v,
		short v => v,
		ushort v => v,
		int v => v,
		uint v => v,
		long v => v,
		ulong v => (long)v,
		_ => fallback,
	};

	public float Float( string name, float fallback = 0 ) => Fields.GetValueOrDefault( name ) switch
	{
		float v => v,
		double v => (float)v,
		_ => fallback,
	};

	public Vector3 Vector( string name, Vector3 fallback = default ) => Object( name ) is { } v
		? new Vector3( v.Float( "X" ), v.Float( "Y" ), v.Float( "Z" ) )
		: fallback;

	public override string ToString() => Type;
}

// Path is null when only the hash is stored
internal sealed record RedResourceRef( string Path, ulong Hash )
{
	public bool IsEmpty => Hash == 0;

	public static RedResourceRef FromPath( string path ) => string.IsNullOrWhiteSpace( path ) ? null : new( ResourcePath.Normalize( path ), ResourcePath.Hash( path ) );

	public override string ToString() => Path ?? $"0x{Hash:X16}";
}

internal sealed class RedBuffer
{
	readonly object _lock = new();
	readonly Action<byte[]> _read;
	readonly ReadOnlyMemory<byte>? _inline;
	byte[] _data;

	// read must be thread safe and fill the first size bytes of the array
	public RedBuffer( int size, Action<byte[]> read )
	{
		Size = size;
		_read = read;
	}

	public RedBuffer( byte[] data )
	{
		Size = data.Length;
		_data = data;
	}

	public RedBuffer( ReadOnlyMemory<byte> data )
	{
		Size = data.Length;
		_inline = data;
	}

	public int Size { get; }

	public ReadOnlyMemory<byte> Memory
	{
		get
		{
			lock ( _lock )
			{
				if ( _data is not null ) return _data;
				if ( _inline is { } inline ) return inline;
			}

			return Data;
		}
	}

	public byte[] Data
	{
		get
		{
			lock ( _lock )
			{
				if ( _data is null )
				{
					var data = new byte[Size];
					if ( _inline is { } inline )
						inline.Span.CopyTo( data );
					else
						_read( data );
					_data = data;
				}

				return _data;
			}
		}
	}

	// Doesn't keep the data: for large buffers decoded once, into an array from Scratch
	public void ReadInto( byte[] destination )
	{
		byte[] data;
		lock ( _lock )
			data = _data;

		if ( data is not null )
			data.CopyTo( destination, 0 );
		else if ( _inline is { } inline )
			inline.Span.CopyTo( destination );
		else
			_read( destination );
	}
}

internal sealed record RedVariant( string Type, object Value );

internal readonly record struct RedImport( string Path, string ClassName, ushort Flags );
