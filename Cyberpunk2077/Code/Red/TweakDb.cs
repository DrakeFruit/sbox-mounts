using System.Text;
using Cyberpunk2077.Red;

namespace Cyberpunk2077;

// Only the float and record-reference flats of the compiled TweakDB. IDs are CRC32 plus byte length, so references can be followed without a name dictionary.
internal sealed class TweakDb
{
	readonly Dictionary<ulong, float> _floats = new();
	readonly Dictionary<ulong, ulong> _ids = new();
	readonly Dictionary<ulong, ulong[]> _idArrays = new();

	public bool TryGetFloat( ulong id, out float value ) => _floats.TryGetValue( id, out value );
	public bool TryGetId( ulong id, out ulong value ) => _ids.TryGetValue( id, out value );
	public bool TryGetIds( ulong id, out ulong[] value ) => _idArrays.TryGetValue( id, out value );

	public static ulong Id( string name ) => Append( 0, name );

	public static ulong Append( ulong id, string suffix )
	{
		var bytes = Encoding.UTF8.GetBytes( suffix );
		var length = (id >> 32) + (ulong)bytes.Length;
		if ( length > byte.MaxValue ) throw new ArgumentException( "TweakDB names cannot exceed 255 bytes.", nameof( suffix ) );
		var crc = ~(uint)id;
		foreach ( var b in bytes )
		{
			crc ^= b;
			for ( var i = 0; i < 8; i++ ) crc = (crc >> 1) ^ (0xEDB88320u & (uint)-(int)(crc & 1));
		}
		return (length << 32) | ~crc;
	}

	// Reads version 8/4 flat pools; other flat types are skipped
	public static TweakDb Read( byte[] data )
	{
		using var stream = new MemoryStream( data, writable: false );
		using var reader = new BinaryReader( stream );
		if ( reader.ReadUInt32() != 0x0BB1DB47 || reader.ReadUInt32() != 8 || reader.ReadUInt32() != 4 )
			throw new InvalidDataException( "Unsupported TweakDB format." );
		reader.ReadUInt32(); // record checksum
		var flatsOffset = reader.ReadUInt32();
		var recordsOffset = reader.ReadUInt32();
		if ( flatsOffset > data.Length - 4 || recordsOffset > data.Length || recordsOffset <= flatsOffset )
			throw new InvalidDataException( "Invalid TweakDB offsets." );
		stream.Position = flatsOffset;
		var typeCount = reader.ReadInt32();
		if ( typeCount < 0 || typeCount > (recordsOffset - stream.Position) / 20 ) throw new InvalidDataException( "Invalid TweakDB flat type count." );
		var types = new (ulong Hash, uint Offset)[typeCount];
		for ( var i = 0; i < types.Length; i++ )
		{
			var hash = reader.ReadUInt64();
			reader.ReadUInt32(); // declared value count (can differ from the pool)
			reader.ReadUInt32(); // declared key count
			types[i] = (hash, reader.ReadUInt32());
		}

		var floatHash = Hash( "Float" );
		var idHash = Hash( "TweakDBID" );
		var idsHash = Hash( "array:TweakDBID" );
		var db = new TweakDb();
		foreach ( var type in types )
		{
			if ( type.Hash != floatHash && type.Hash != idHash && type.Hash != idsHash ) continue;
			var end = (long)recordsOffset;
			foreach ( var other in types )
				if ( other.Offset > type.Offset && other.Offset < end ) end = other.Offset;
			if ( type.Offset < flatsOffset || type.Offset > end - 4 ) throw new InvalidDataException( "Invalid TweakDB flat pool offset." );
			stream.Position = type.Offset;
			var count = reader.ReadInt32();
			if ( count < 0 || count > end - stream.Position ) throw new InvalidDataException( "Invalid TweakDB value count." );
			var values = new object[count];
			for ( var i = 0; i < count; i++ )
			{
				if ( type.Hash == floatHash ) values[i] = reader.ReadSingle();
				else if ( type.Hash == idHash ) values[i] = reader.ReadUInt64();
				else
				{
					var pos = checked((int)stream.Position);
					var length = RedVlq.Read( data.AsSpan( 0, (int)end ), ref pos );
					stream.Position = pos;
					if ( length < 0 || length > (end - pos) / 8 ) throw new InvalidDataException( "Invalid TweakDB array length." );
					var ids = new ulong[length];
					for ( var j = 0; j < length; j++ ) ids[j] = reader.ReadUInt64();
					values[i] = ids;
				}
				if ( stream.Position > end ) throw new InvalidDataException( "Truncated TweakDB flat pool." );
			}
			if ( stream.Position > end - 4 ) throw new InvalidDataException( "Truncated TweakDB flat keys." );
			var keyCount = reader.ReadInt32();
			if ( keyCount < 0 || keyCount > (end - stream.Position) / 12 ) throw new InvalidDataException( "Invalid TweakDB flat key count." );
			for ( var i = 0; i < keyCount; i++ )
			{
				var id = reader.ReadUInt64();
				var index = reader.ReadInt32();
				if ( (uint)index >= values.Length ) throw new InvalidDataException( "Invalid TweakDB value index." );
				switch ( values[index] )
				{
					case float value: db._floats.Add( id, value ); break;
					case ulong value: db._ids.Add( id, value ); break;
					case ulong[] value: db._idArrays.Add( id, value ); break;
				}
			}
		}
		return db;
	}

	static ulong Hash( string name )
	{
		var hash = 14695981039346656037UL;
		foreach ( var b in Encoding.UTF8.GetBytes( name ) ) hash = unchecked((hash ^ b) * 1099511628211UL);
		return hash;
	}
}

public sealed partial class GameMount
{
	readonly object _tweakDbLock = new();
	TweakDb _tweakDb;
	bool _tweakDbLoaded;

	internal TweakDb GetTweakDb()
	{
		lock ( _tweakDbLock )
		{
			if ( _tweakDbLoaded ) return _tweakDb;
			const string path = "r6/cache/tweakdb.bin";
			try
			{
				if ( FileSystem?.FileExists( path ) == true ) _tweakDb = TweakDb.Read( FileSystem.ReadAllBytes( path ).ToArray() );
			}
			catch ( Exception e ) when ( e is IOException or InvalidDataException or UnauthorizedAccessException )
			{
				Log.Warning( e, "Couldn't read Cyberpunk 2077's TweakDB" );
			}
			_tweakDbLoaded = true;
			return _tweakDb;
		}
	}

	internal void ClearTweakDb()
	{
		lock ( _tweakDbLock )
		{
			_tweakDb = null;
			_tweakDbLoaded = false;
		}
	}
}
