using System.Buffers.Binary;
using System.Text;

namespace Cyberpunk2077.Red;

// CR2W layout (little endian): a 40 byte header ("CR2W", version 195, flags, timestamp, build, objects end, buffers end,
// crc, table count) and 10 table descriptors of (offset, count, crc). Tables: 0 string data (count = bytes),
// 1 names (string offset, hash), 2 imports (path string offset, class name, flags), 3 properties (unused),
// 4 exports (class name, flags, parent, size, offset, template, crc), 5 buffers (flags, index, offset, disk size,
// memory size, crc), 6 embedded files (import, export, path hash). Buffer offsets address the file as
// ArchiveSet.ReadFile(ulong) returns it.
internal sealed class Cr2wFile
{
	const uint Magic = 0x57325243; // "CR2W"
	const uint MinimumVersion = 195;
	const int HeaderSize = 160;
	const int TableDescriptorsOffset = 40;

	readonly record struct Table( int Offset, int Count, int EntrySize )
	{
		public long End => Offset + (long)Count * EntrySize;
	}

	readonly record struct Layout( Table Strings, Table Names, Table Imports, Table Exports, Table Buffers, Table Embedded );

	readonly RedBuffer[] _buffers;

	// Natively serialized data a class stores after its properties, when not decoded (byte[]).
	public const string NativeField = RedValueReader.NativeField;

	public IReadOnlyList<RedObject> Objects { get; }

	public RedObject Root => Objects.Count > 0 ? Objects[0] : null;

	public IReadOnlyList<RedImport> Imports { get; }

	// Resources stored inside this file (import flag 8), by depot path hash, as the root object of their chunks.
	public IReadOnlyDictionary<ulong, RedObject> EmbeddedFiles { get; }

	Cr2wFile( RedObject[] objects, RedImport[] imports, RedBuffer[] buffers, Dictionary<ulong, RedObject> embedded )
	{
		Objects = objects;
		Imports = imports;
		EmbeddedFiles = embedded;
		_buffers = buffers;
	}

	public RedBuffer Buffer( int index ) => index >= 1 && index <= _buffers.Length ? _buffers[index - 1] : null;

	public delegate RedBuffer BufferSource( uint offset, uint storedSize, uint size );

	public static Cr2wFile Read( byte[] file, BufferSource source = null )
	{
		ArgumentNullException.ThrowIfNull( file );

		var layout = ReadLayout( file, false );
		var names = ReadNames( file, layout, false );
		var imports = ReadImports( file, layout, names, false );

		Require( file, layout.Exports, false );
		Require( file, layout.Buffers, false );
		Require( file, layout.Embedded, false );

		var buffers = new RedBuffer[layout.Buffers.Count];
		for ( var i = 0; i < buffers.Length; i++ )
		{
			var entry = file.AsSpan( layout.Buffers.Offset + i * layout.Buffers.EntrySize );
			var offset = BinaryPrimitives.ReadUInt32LittleEndian( entry[8..] );
			var diskSize = BinaryPrimitives.ReadUInt32LittleEndian( entry[12..] );
			var memorySize = BinaryPrimitives.ReadUInt32LittleEndian( entry[16..] );
			buffers[i] = source?.Invoke( offset, diskSize, memorySize ) ?? InFile( file, offset, diskSize, memorySize );
		}

		var reader = new Reader( file, names, imports, buffers, layout.Exports );
		reader.ReadAll();

		var embedded = new Dictionary<ulong, RedObject>();
		for ( var i = 0; i < layout.Embedded.Count; i++ )
		{
			var entry = file.AsSpan( layout.Embedded.Offset + i * layout.Embedded.EntrySize );
			var importIndex = BinaryPrimitives.ReadUInt32LittleEndian( entry );
			var exportIndex = BinaryPrimitives.ReadUInt32LittleEndian( entry[4..] );
			var pathHash = BinaryPrimitives.ReadUInt64LittleEndian( entry[8..] );

			if ( exportIndex >= reader.Objects.Length ) throw new InvalidDataException( $"Embedded file {i} points at missing export {exportIndex}." );

			var hash = importIndex >= 1 && importIndex <= imports.Length ? ResourcePath.Hash( imports[importIndex - 1].Path ) : pathHash;
			if ( hash != 0 ) embedded[hash] = reader.Objects[exportIndex];
		}

		return new Cr2wFile( reader.Objects, imports, buffers, embedded );
	}

	// Import table only, for name discovery; file may be a prefix. Throws EndOfStreamException if the tables extend past it.
	public static IReadOnlyList<RedImport> ReadImports( ReadOnlySpan<byte> file )
	{
		var layout = ReadLayout( file, true );
		var names = ReadNames( file, layout, true );
		return ReadImports( file, layout, names, true );
	}

	static RedBuffer InFile( byte[] file, uint offset, uint diskSize, uint memorySize )
	{
		if ( memorySize > Array.MaxLength ) throw new InvalidDataException( "Buffer is too large." );

		return new RedBuffer( (int)memorySize, destination =>
		{
			if ( offset > file.Length || diskSize > file.Length - offset )
				throw new InvalidDataException( $"Buffer at {offset} ({diskSize} bytes) is outside the {file.Length} byte file." );

			Kark.Decompress( file.AsSpan( (int)offset, (int)diskSize ), destination.AsSpan( 0, (int)memorySize ) );
		} );
	}

	static void Require( ReadOnlySpan<byte> file, long end, bool prefix )
	{
		if ( end <= file.Length ) return;
		if ( prefix ) throw new EndOfStreamException( $"CR2W tables need {end} bytes, only {file.Length} given." );
		throw new InvalidDataException( $"CR2W tables extend to {end}, past the {file.Length} byte file." );
	}

	static void Require( ReadOnlySpan<byte> file, Table table, bool prefix ) => Require( file, table.End, prefix );

	static Layout ReadLayout( ReadOnlySpan<byte> file, bool prefix )
	{
		if ( file.Length >= 4 && BinaryPrimitives.ReadUInt32LittleEndian( file ) != Magic ) throw new InvalidDataException( "Not a CR2W file." );
		Require( file, HeaderSize, prefix );

		var version = BinaryPrimitives.ReadUInt32LittleEndian( file[4..] );
		if ( version < MinimumVersion ) throw new InvalidDataException( $"Unsupported CR2W version {version}." );

		return new Layout(
			ReadTable( file, 0, 1 ),
			ReadTable( file, 1, 8 ),
			ReadTable( file, 2, 8 ),
			ReadTable( file, 4, 24 ),
			ReadTable( file, 5, 24 ),
			ReadTable( file, 6, 16 ) );
	}

	static Table ReadTable( ReadOnlySpan<byte> file, int index, int entrySize )
	{
		var descriptor = file[(TableDescriptorsOffset + index * 12)..];
		var offset = BinaryPrimitives.ReadUInt32LittleEndian( descriptor );
		var count = BinaryPrimitives.ReadUInt32LittleEndian( descriptor[4..] );
		if ( count == 0 ) return new Table( 0, 0, entrySize );

		if ( offset < HeaderSize || offset + (long)count * entrySize > int.MaxValue )
			throw new InvalidDataException( $"CR2W table {index} is invalid." );

		return new Table( (int)offset, (int)count, entrySize );
	}

	static string[] ReadNames( ReadOnlySpan<byte> file, Layout layout, bool prefix )
	{
		Require( file, layout.Strings, prefix );
		Require( file, layout.Names, prefix );

		var names = new string[layout.Names.Count];
		for ( var i = 0; i < names.Length; i++ )
			names[i] = ReadTableString( file, layout.Strings, BinaryPrimitives.ReadUInt32LittleEndian( file[(layout.Names.Offset + i * 8)..] ) );

		return names;
	}

	static RedImport[] ReadImports( ReadOnlySpan<byte> file, Layout layout, string[] names, bool prefix )
	{
		Require( file, layout.Imports, prefix );

		var imports = new RedImport[layout.Imports.Count];
		for ( var i = 0; i < imports.Length; i++ )
		{
			var entry = file[(layout.Imports.Offset + i * 8)..];
			var path = ReadTableString( file, layout.Strings, BinaryPrimitives.ReadUInt32LittleEndian( entry ) );
			var className = BinaryPrimitives.ReadUInt16LittleEndian( entry[4..] );
			var flags = BinaryPrimitives.ReadUInt16LittleEndian( entry[6..] );
			if ( className >= names.Length ) throw new InvalidDataException( $"Import {i} has an invalid class name." );

			imports[i] = new RedImport( ResourcePath.Normalize( path ), names[className], flags );
		}

		return imports;
	}

	static string ReadTableString( ReadOnlySpan<byte> file, Table strings, uint offset )
	{
		if ( offset >= strings.Count ) throw new InvalidDataException( $"String offset {offset} is outside the string table." );

		var text = file.Slice( strings.Offset + (int)offset, strings.Count - (int)offset );
		var length = text.IndexOf( (byte)0 );
		if ( length < 0 ) throw new InvalidDataException( "Unterminated string in the string table." );

		return Encoding.UTF8.GetString( text[..length] );
	}

	// Chunk data: a zero byte, then tagged properties (name, type, size including itself, value) until a zero name.
	sealed class Reader : RedValueReader
	{
		static readonly HashSet<string> NativeOnly = new( StringComparer.Ordinal )
		{
			"AreaShapeOutline", "gameCompiledCoverData", "gameCompiledSmartObjectData", "gameCompiledShootingSpotData", "gameSmartObjectAnimationDatabase",
		};

		// Classes whose native data is decoded; failing to decode them fails the file.
		static readonly HashSet<string> DecodedNative = new( StringComparer.Ordinal ) { "CMaterialInstance", "C2dArray" };

		readonly string[] _names;
		readonly RedResourceRef[] _imports;
		readonly RedBuffer[] _buffers;
		readonly Table _exports;

		public RedObject[] Objects { get; }

		public Reader( byte[] data, string[] names, RedImport[] imports, RedBuffer[] buffers, Table exports ) : base( data )
		{
			_names = names;
			_buffers = buffers;
			_exports = exports;
			_imports = imports.Select( x => RedResourceRef.FromPath( x.Path ) ).ToArray();

			Objects = new RedObject[exports.Count];
			for ( var i = 0; i < Objects.Length; i++ )
				Objects[i] = new RedObject( Name( BinaryPrimitives.ReadUInt16LittleEndian( data.AsSpan( exports.Offset + i * exports.EntrySize ) ) ) );
		}

		public void ReadAll()
		{
			for ( var i = 0; i < Objects.Length; i++ )
			{
				var entry = Data.AsSpan( _exports.Offset + i * _exports.EntrySize );
				var size = BinaryPrimitives.ReadUInt32LittleEndian( entry[8..] );
				var offset = BinaryPrimitives.ReadUInt32LittleEndian( entry[12..] );
				if ( offset > Data.Length || size > Data.Length - offset )
					throw new InvalidDataException( $"Export {i} ({Objects[i].Type}) is outside the file." );

				ReadChunk( Objects[i], (int)offset, (int)(offset + size) );
			}
		}

		void ReadChunk( RedObject target, int start, int end )
		{
			if ( start == end ) return;

			if ( NativeOnly.Contains( target.Type ) || Data[start] != 0 )
			{
				target.Fields[NativeField] = Slice( start, end );
				return;
			}

			var position = start;
			try
			{
				ReadProperties( target, ref position, end );
			}
			catch ( InvalidDataException ) when ( !DecodedNative.Contains( target.Type ) )
			{
				target.Fields.Clear();
				target.Fields[NativeField] = Slice( start, end );
				return;
			}

			if ( position == end ) return;

			try
			{
				switch ( target.Type )
				{
					case "CMaterialInstance": ReadMaterialValues( target, ref position, end ); break;
					case "C2dArray": Read2dArray( target, ref position, end ); break;
				}
			}
			catch ( InvalidDataException e )
			{
				throw new InvalidDataException( $"Couldn't decode {target.Type} native data: {e.Message}", e );
			}

			if ( position < end ) target.Fields[NativeField] = Slice( position, end );
		}

		void ReadProperties( RedObject target, ref int position, int limit )
		{
			if ( Take( ref position, 1, limit )[0] != 0 ) throw new InvalidDataException( $"{target.Type} has no property list." );

			while ( true )
			{
				var name = ReadUInt16( ref position, limit );
				if ( name == 0 ) return;

				var type = ReadUInt16( ref position, limit );
				var sizeStart = position;
				var size = ReadUInt32( ref position, limit );
				if ( size < 4 || size > limit - sizeStart ) throw new InvalidDataException( $"{target.Type}.{Name( name )} has an invalid size." );

				var end = sizeStart + (int)size;
				target.Fields[Name( name )] = ReadField( Type( Name( type ) ), position, end, end, end, out _ );
				position = end;
			}
		}

		// CMaterialInstance parameters: a count, then (size including itself, name, type, value) entries.
		void ReadMaterialValues( RedObject target, ref int position, int limit )
		{
			var count = ReadCount( ReadUInt32( ref position, limit ), position, limit );
			var values = new object[count];

			for ( var i = 0; i < count; i++ )
			{
				var start = position;
				var size = ReadUInt32( ref position, limit );
				if ( size < 8 || size > limit - start ) throw new InvalidDataException( $"Material value {i} has an invalid size." );

				var key = Name( ReadUInt16( ref position, limit ) );
				var type = Name( ReadUInt16( ref position, limit ) );
				var end = start + (int)size;

				var pair = new RedObject( "CKeyValuePair" );
				pair.Fields["key"] = key;
				pair.Fields["value"] = new RedVariant( type, ReadField( Type( type ), position, end, end, end, out _ ) );
				values[i] = pair;
				position = end;
			}

			target.Fields["values"] = values;
		}

		// C2dArray: headers, then rows of cells, all strings with variable length counts.
		void Read2dArray( RedObject target, ref int position, int limit )
		{
			target.Fields["headers"] = ReadStrings( ref position, limit );

			var rows = new object[ReadCount( ReadVlq( ref position, limit ), position, limit )];
			for ( var i = 0; i < rows.Length; i++ )
				rows[i] = ReadStrings( ref position, limit );
			target.Fields["data"] = rows;
		}

		object[] ReadStrings( ref int position, int limit )
		{
			var strings = new object[ReadCount( ReadVlq( ref position, limit ), position, limit )];
			for ( var i = 0; i < strings.Length; i++ )
				strings[i] = ReadString( ref position, limit );

			return strings;
		}

		protected override string Name( int index ) => index >= 0 && index < _names.Length ? _names[index] : throw new InvalidDataException( $"Name index {index} is out of range." );

		protected override RedObject ReadClass( string type, ref int position, int limit, int end )
		{
			var value = new RedObject( type );
			ReadProperties( value, ref position, limit );
			return value;
		}

		// A variable length byte count: negative for UTF-8 bytes, positive for UTF-16 characters.
		protected override string ReadString( ref int position, int limit )
		{
			var length = ReadVlq( ref position, limit );
			if ( length <= 0 ) return ReadUtf8( ref position, -length, limit );
			if ( length > (limit - position) / 2 ) throw new InvalidDataException( "String runs past the end of its data." );

			return Encoding.Unicode.GetString( Take( ref position, length * 2, limit ) );
		}

		protected override ulong ReadTweakDbId( ref int position, int limit ) => ReadUInt64( ref position, limit );

		protected override RedObject ReadHandle( ref int position, int limit )
		{
			var index = (int)ReadUInt32( ref position, limit );
			if ( index == 0 ) return null;
			if ( index < 0 || index > Objects.Length ) throw new InvalidDataException( $"Handle to missing export {index}." );

			return Objects[index - 1];
		}

		protected override RedResourceRef ReadResourceRef( ref int position, int limit )
		{
			var index = ReadUInt16( ref position, limit );
			if ( index == 0 ) return null;
			if ( index > _imports.Length ) throw new InvalidDataException( $"Reference to missing import {index}." );

			return _imports[index - 1];
		}

		// The set flags' names, terminated by name 0.
		protected override string[] ReadBitfield( ref int position, int limit )
		{
			var flags = new List<string>();
			while ( ReadUInt16( ref position, limit ) is var name && name != 0 )
				flags.Add( Name( name ) );

			return flags.ToArray();
		}

		// 0x80000000 | a 1-based buffer table index, or an inline byte count followed by the bytes.
		protected override RedBuffer ReadDataBuffer( ref int position, int limit )
		{
			var value = ReadUInt32( ref position, limit );
			if ( (value & 0x80000000) != 0 )
				return TableBuffer( (int)(value & 0x7FFFFFFF) );

			var start = position;
			Take( ref position, ReadCount( value, position, limit ), limit );
			return new RedBuffer( new ReadOnlyMemory<byte>( Data, start, (int)value ) );
		}

		protected override RedBuffer ReadDeferredBuffer( ref int position, int limit )
		{
			var index = ReadUInt16( ref position, limit );
			return index == 0 ? null : TableBuffer( index );
		}

		RedBuffer TableBuffer( int index ) => index >= 1 && index <= _buffers.Length ? _buffers[index - 1] : throw new InvalidDataException( $"Reference to missing buffer {index}." );

		// A type name, a size including itself, then the value. Type 0 is an empty variant.
		protected override RedVariant ReadVariant( ref int position, int limit )
		{
			var type = ReadUInt16( ref position, limit );
			var sizeStart = position;
			var size = ReadUInt32( ref position, limit );
			if ( size < 4 || size > limit - sizeStart ) throw new InvalidDataException( "Variant has an invalid size." );

			var end = sizeStart + (int)size;
			if ( type == 0 )
			{
				position = end;
				return null;
			}

			var typeName = Name( type );
			var value = ReadField( Type( typeName ), position, end, end, end, out _ );
			position = end;
			return new RedVariant( typeName, value );
		}
	}
}
