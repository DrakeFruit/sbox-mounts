using System;
using System.IO;

namespace UnrealEngine2.Formats;

internal readonly record struct PropertyTag( string Name, int Type, int ArrayIndex, bool BoolValue, long End )
{
	public static bool Read( BinaryReader reader, string[] names, long limit, out PropertyTag tag )
		=> ReadCore( reader, null, names, limit, out tag );

	public static bool Read( BinaryReader reader, UnrealPackage package, long limit, out PropertyTag tag )
		=> ReadCore( reader, package, package.Names, limit, out tag );

	static bool ReadCore( BinaryReader reader, UnrealPackage package, string[] names, long limit, out PropertyTag tag )
	{
		tag = default;
		var stream = reader.BaseStream;
		bool bioshock = package?.IsBioshock == true;
		int name = reader.ReadIndex();
		int number = bioshock ? reader.ReadInt32() : 0;
		if ( (uint)name >= names.Length || stream.Position > limit ) throw new InvalidDataException( "Invalid property name." );
		if ( name == 0 && number == 0 ) return false;
		if ( number < 0 || number > 1 << 20 ) throw new InvalidDataException( "Invalid property number." );
		string propertyName = number == 0 ? names[name] : string.Concat( names[name], (number - 1).ToString() );
		if ( propertyName.Equals( "None", StringComparison.OrdinalIgnoreCase ) ) return false;
		int info = reader.ReadByte(), type = info & 15;
		string structName = null;
		if ( type == 10 )
		{
			int structIndex = reader.ReadIndex();
			int structNumber = bioshock ? reader.ReadInt32() : 0;
			if ( (uint)structIndex >= names.Length || structNumber < 0 || structNumber > 1 << 20 )
				throw new InvalidDataException( "Invalid property struct name." );
			structName = structNumber == 0 ? names[structIndex] : string.Concat( names[structIndex], (structNumber - 1).ToString() );
		}
		int size = ((info >> 4) & 7) switch
		{
			0 => 1, 1 => 2, 2 => 4, 3 => 12, 4 => 16, 5 => reader.ReadByte(), 6 => reader.ReadUInt16(), _ => reader.ReadInt32()
		};
		bool flag = (info & 128) != 0;
		int index = 0;
		if ( type != 3 && flag )
		{
			index = reader.ReadByte();
			if ( index >= 192 ) index = ((index & 63) << 24) | (reader.ReadByte() << 16) | (reader.ReadByte() << 8) | reader.ReadByte();
			else if ( index >= 128 ) index = ((index & 127) << 8) | reader.ReadByte();
		}
		long valueStart = stream.Position;
		long end = valueStart + (type == 3 ? 0 : size);
		if ( size < 0 || end > limit ) throw new InvalidDataException( "Property exceeds its export." );
		if ( bioshock && type == 10 && !IsNativeStruct( structName ) )
		{
			// BioShock writes non-native structs as a tagged property list ending in None. Its stored size can be a byte or two off,
			// so take the real end from the list itself. Restore the position so the caller reads the value from its start.
			while ( ReadCore( reader, package, names, limit, out var field ) )
			{
				stream.Position = field.End;
				if ( stream.Position > limit ) throw new InvalidDataException( "Struct property exceeds its export." );
			}
			end = stream.Position;
			stream.Position = valueStart;
		}
		else if ( bioshock && type == 9 )
		{
			// Arrays of script structs are counted lists of tagged properties too; their stored size can share the struct size drift.
			// Sniff the layout and only trust it when it lands close to the stored size.
			long restore = stream.Position;
			try
			{
				int count = reader.ReadIndex();
				if ( count >= 0 && count <= 4096 )
				{
					bool parsed = true;
					for ( int i = 0; i < count && parsed; i++ )
					{
						while ( ReadCore( reader, package, names, limit, out var field ) )
						{
							stream.Position = field.End;
							if ( stream.Position > limit ) { parsed = false; break; }
						}
					}
					long actual = stream.Position;
					if ( parsed && Math.Abs( actual - end ) <= 16 ) end = actual;
				}
			}
			catch ( InvalidDataException ) { }
			stream.Position = restore;
		}
		tag = new( propertyName, type, index, type == 3 && flag, end );
		return true;
	}

	static bool IsNativeStruct( string name ) => name is "Vector" or "Rotator" or "Color" or "LinearColor" or "Coords" or "Vector2D"
		or "Box" or "Sphere" or "Plane" or "Matrix" or "Quat" or "Scale" or "Rotation" or "Range" or "PointRegion" or "Guid" or "IntPoint" or "Vector4" or "TwoVectors";
}
