using System;
using System.IO;
using System.Text;

namespace UnrealEngine2.Formats;

internal sealed class UnrealPackage
{
	internal readonly record struct ObjectRef( int Name, int Outer, int Number = 0 );
	readonly record struct Import( ObjectRef Object, ObjectRef ClassName );
	internal readonly record struct Export( ObjectRef Object, int Class, int Super, int Offset, int Size, uint Flags );

	public string[] Names { get; }
	readonly Import[] imports;
	public Export[] Exports { get; }
	internal bool IsBioshock { get; }

	// Retail UE2 packages can retain the source text associated with a class.
	public string ClassText( Stream stream, Export export )
	{
		using var header = new ExportReader( stream, this, export );
		header.ReadIndex(); // Super field
		header.ReadIndex(); // Next field
		int id = header.ReadIndex();
		if ( id <= 0 || id > Exports.Length || ClassName( Exports[id - 1] ) != "TextBuffer" ) return null;
		using var text = new ExportReader( stream, this, Exports[id - 1] );
		while ( text.ReadTag( out var tag ) ) stream.Position = tag.End;
		text.Skip( 8 ); // Editor cursor and scroll position
		return text.ReadText( text.End - stream.Position );
	}

	// Only the object directory is read at mount time. Export data can be opened independently.
	public UnrealPackage( Stream stream )
	{
		using var reader = new BinaryReader( stream, System.Text.Encoding.UTF8, leaveOpen: true );
		if ( reader.ReadUInt32() != 0x9E2A83C1 ) throw new InvalidDataException( "Invalid Unreal package signature." );
		var version = reader.ReadUInt16();
		var licensee = reader.ReadUInt16();
		bool legacy = version == 118 && licensee == 2;
		bool bioshock = version == 142 && licensee == 56;
		if ( !legacy && !bioshock ) throw new InvalidDataException( $"Unsupported Unreal package version {version}/{licensee}." );
		IsBioshock = bioshock;
		reader.ReadUInt32(); // Package flags.
		long packageLength = stream.Length;
		var names = Table( 6 );
		var exports = Table( 12 );
		var importTable = Table( 7 );

		stream.Position = names.Offset;
		Names = new string[names.Count];
		Span<byte> scratch = stackalloc byte[256];
		for ( int i = 0; i < Names.Length; ++i )
		{
			if ( bioshock )
			{
				int length = reader.ReadIndex(); // UTF-16 code units, including the terminator.
				int bytes = checked(length * 2);
				if ( length <= 0 || bytes > packageLength - stream.Position - 8 ) throw new InvalidDataException( "Invalid package name." );
				Span<byte> data = bytes <= scratch.Length ? scratch[..bytes] : new byte[bytes];
				stream.ReadExactly( data );
				if ( data[^1] != 0 || data[^2] != 0 ) throw new InvalidDataException( "Incomplete package name." );
				Names[i] = Encoding.Unicode.GetString( data[..^2] );
				reader.ReadUInt64(); // Name flags/hash.
			}
			else
			{
				Names[i] = reader.ReadName();
				reader.ReadUInt32();
			}
		}

		(int Name, int Number) ReadNameRef()
		{
			int index = NameIndex();
			int number = bioshock ? reader.ReadInt32() : 0;
			if ( number < 0 || number > 1 << 20 ) throw new InvalidDataException( "Invalid name number." );
			return (index, number);
		}

		stream.Position = importTable.Offset;
		imports = new Import[importTable.Count];
		for ( int i = 0; i < imports.Length; ++i )
		{
			ReadNameRef(); // Class package.
			var className = ReadNameRef();
			int outer = reader.ReadInt32();
			var name = ReadNameRef();
			imports[i] = new( new( name.Name, outer, name.Number ), new( className.Name, 0, className.Number ) );
		}

		stream.Position = exports.Offset;
		Exports = new Export[exports.Count];
		for ( int i = 0; i < Exports.Length; ++i )
		{
			int type = reader.ReadIndex();
			int super = reader.ReadIndex();
			int outer = reader.ReadInt32();
			(int Name, int Number) name;
			uint flags;
			int size, offset;
			if ( bioshock )
			{
				reader.ReadInt32(); // Unknown (version >= 132).
				name = ReadNameRef();
				flags = reader.ReadUInt32();
				reader.ReadUInt32(); // Upper 32 bits of the object flags.
				size = reader.ReadIndex();
				offset = size == 0 ? 0 : reader.ReadIndex();
				reader.ReadInt32(); // Unknown (version >= 130).
			}
			else
			{
				name = ReadNameRef();
				flags = reader.ReadUInt32();
				size = reader.ReadIndex();
				offset = size == 0 ? 0 : reader.ReadIndex();
			}
			if ( size < 0 || offset < 0 || (long)offset + size > packageLength )
				throw new InvalidDataException( "Export extends outside its package." );
			Exports[i] = new( new( name.Name, outer, name.Number ), type, super, offset, size, flags );
		}

		(int Count, int Offset) Table( int minimumStride )
		{
			int count = reader.ReadInt32(), offset = reader.ReadInt32();
			if ( count < 0 || offset < 0 || offset + (long)count * minimumStride > packageLength )
				throw new InvalidDataException( "Invalid package directory." );
			return (count, offset);
		}

		int NameIndex()
		{
			int index = reader.ReadIndex();
			return (uint)index < Names.Length ? index : throw new InvalidDataException( "Invalid name reference." );
		}
	}

	ObjectRef Resolve( int index ) => index > 0 && index <= Exports.Length ? Exports[index - 1].Object
		: index < 0 && index >= -imports.Length ? imports[-index - 1].Object : throw new InvalidDataException( "Invalid object reference." );

	internal string ObjectName( ObjectRef obj )
	{
		string name = Names[obj.Name];
		return obj.Number == 0 ? name : string.Concat( name, (obj.Number - 1).ToString() );
	}

	public string ClassName( Export export ) => export.Class == 0 ? "Class" : ObjectName( Resolve( export.Class ) );

	public string ClassName( int reference ) => reference > 0 && reference <= Exports.Length ? ClassName( Exports[reference - 1] )
		: reference < 0 && reference >= -imports.Length ? ObjectName( imports[-reference - 1].ClassName ) : throw new InvalidDataException( "Invalid object reference." );

	// Imports already include the package in their outer chain.
	public string ObjectPath( int reference, string packageName ) =>
		ObjectPath( Resolve( reference ), reference > 0 ? packageName : null );

	public string ObjectPath( ObjectRef obj, string packageName = null )
	{
		string name = ObjectName( obj );
		if ( obj.Outer == 0 ) return packageName is null ? name : string.Concat( packageName, "/", name );
		obj = Resolve( obj.Outer );
		if ( packageName is null && obj.Outer == 0 ) return string.Concat( ObjectName( obj ), "/", name );

		// Build nested paths from the leaf backwards without allocating each intermediate path.
		Span<char> buffer = stackalloc char[256];
		if ( name.Length > buffer.Length ) buffer = new char[name.Length];
		int start = buffer.Length - name.Length;
		name.AsSpan().CopyTo( buffer[start..] );
		for ( int depth = 0; ; depth++ )
		{
			if ( depth >= (long)imports.Length + Exports.Length ) throw new InvalidDataException( "Cyclic object outer." );
			var segment = ObjectName( obj );
			if ( start <= segment.Length )
			{
				var grown = new char[Math.Max( checked(buffer.Length * 2), checked(buffer.Length - start + segment.Length + 1) )];
				buffer[start..].CopyTo( grown.AsSpan( start + grown.Length - buffer.Length ) );
				start += grown.Length - buffer.Length;
				buffer = grown;
			}
			buffer[--start] = '/';
			start -= segment.Length;
			segment.AsSpan().CopyTo( buffer[start..] );
			if ( obj.Outer == 0 ) return packageName is null ? new string( buffer[start..] ) : string.Concat( packageName, "/", buffer[start..] );
			obj = Resolve( obj.Outer );
		}
	}
}
