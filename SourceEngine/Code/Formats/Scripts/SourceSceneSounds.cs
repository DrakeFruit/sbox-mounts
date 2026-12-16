using System;
using System.Buffers.Binary;
using System.Text;

namespace Source1;

/// <summary>Reads sound summaries and facial choreography from scenes.image using the CRC of each VCD path.</summary>
internal sealed class SourceSceneSounds
{
	readonly Dictionary<uint, (string Sound, float Duration)> _sounds = [];
	readonly Dictionary<uint, (int Offset, int Size)> _entries = [];
	readonly byte[] _data;
	readonly string[] _strings;
	readonly int _entriesOffset;
	readonly Func<Stream> _open;

	internal SourceSceneSounds( Func<Stream> open )
	{
		using var input = open();
		byte[] data;
		if ( input.CanSeek )
		{
			if ( input.Length > Array.MaxLength ) throw new InvalidDataException( "Scene image is too large." );
			data = new byte[(int)input.Length];
			input.ReadExactly( data );
		}
		else
		{
			using var buffer = new MemoryStream();
			input.CopyTo( buffer );
			data = buffer.ToArray();
		}
		int Int( int offset ) => BinaryPrimitives.ReadInt32LittleEndian( data.AsSpan( offset, 4 ) );
		if ( data.Length < 20 || Int( 0 ) != 0x46495356 || Int( 4 ) != 2 ) return;
		int scenes = Int( 8 ), strings = Int( 12 ), entries = Int( 16 );
		if ( scenes < 0 || strings < 0 || 20L + 4L * strings > entries || entries + 16L * scenes > data.Length ) return;

		// Keep the string table for decoding faces. Reopen seekable images for just the
		// requested scene, while non-seekable sources still need the original payload.
		_open = input.CanSeek ? open : null;
		_data = input.CanSeek ? data[..entries] : data;
		_strings = new string[strings];
		_entriesOffset = entries;
		for ( int i = 0; i < scenes; i++ )
		{
			int entry = entries + i * 16;
			int offset = Int( entry + 4 ), size = Int( entry + 8 );
			if ( offset >= 0 && size > 0 && (long)offset + size <= data.Length )
				_entries[unchecked((uint)Int( entry ))] = (offset, size);
			int summary = Int( entry + 12 );
			if ( summary < 0 || summary > data.Length - 12 || Int( summary + 4 ) != 1 ) continue;
			if ( StringAt( Int( summary + 8 ) ) is { Length: > 0 } sound )
				_sounds[unchecked((uint)Int( entry ))] = (sound, Int( summary ) / 1000f);
		}
	}

	internal string Find( string path ) => _sounds.GetValueOrDefault( PathCrc( path ) ).Sound;
	internal bool Contains( string path ) => _entries.ContainsKey( PathCrc( path ) );
	internal float Duration( string path ) => _sounds.GetValueOrDefault( PathCrc( path ) ).Duration;

	internal FaceScene ReadFace( string path )
	{
		if ( !_entries.TryGetValue( PathCrc( path ), out var entry ) ) return null;
		string RequiredString( int id ) => StringAt( id ) ?? throw new InvalidDataException( "Invalid scene string." );
		var data = _data;
		int offset = entry.Offset;
		if ( _open is not null )
		{
			using var input = _open();
			input.Position = entry.Offset;
			data = new byte[entry.Size];
			input.ReadExactly( data );
			offset = 0;
		}
		using var stream = new MemoryStream( data, offset, entry.Size, writable: false );
		if ( entry.Size >= 17 && data.AsSpan( offset, 4 ).SequenceEqual( "LZMA"u8 ) )
		{
			int size = BitConverter.ToInt32( data, offset + 4 );
			int packed = BitConverter.ToInt32( data, offset + 8 );
			stream.Position = 17;
			using var expanded = new MemoryStream( LzmaDecoder.Decode( stream, packed, size, data.AsSpan( offset + 12, 5 ) ) );
			return FaceScene.Read( expanded, RequiredString );
		}
		return FaceScene.Read( stream, RequiredString );
	}

	string StringAt( int id )
	{
		if ( (uint)id >= _strings.Length ) return null;
		if ( _strings[id] is { } cached ) return cached;
		int start = BitConverter.ToInt32( _data, 20 + id * 4 );
		if ( (uint)start >= _entriesOffset ) return null;
		int end = Array.IndexOf( _data, (byte)0, start, _entriesOffset - start );
		return end < 0 ? null : _strings[id] = Encoding.UTF8.GetString( _data, start, end - start );
	}

	static uint PathCrc( string path )
	{
		uint crc = uint.MaxValue;
		foreach ( byte value in Encoding.UTF8.GetBytes( path.ToLowerInvariant().Replace( '/', '\\' ) ) )
		{
			crc ^= value;
			for ( int bit = 0; bit < 8; bit++ )
				crc = (crc >> 1) ^ ((crc & 1) != 0 ? 0xedb88320u : 0);
		}
		return ~crc;
	}
}
