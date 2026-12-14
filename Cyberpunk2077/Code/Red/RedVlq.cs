namespace Cyberpunk2077.Red;

// First byte: sign (bit 7), continuation (bit 6), 6 value bits. Following bytes: continuation (bit 7), 7 value bits.
internal static class RedVlq
{
	public static int Read( ReadOnlySpan<byte> data, ref int offset )
	{
		if ( offset < 0 || offset >= data.Length ) throw new InvalidDataException( "Truncated variable length integer." );

		int b = data[offset++];
		var negative = (b & 0x80) != 0;
		long value = b & 0x3F;
		var more = (b & 0x40) != 0;

		for ( var shift = 6; more; shift += 7 )
		{
			if ( offset >= data.Length ) throw new InvalidDataException( "Truncated variable length integer." );
			if ( shift > 27 ) throw new InvalidDataException( "Variable length integer is too long." );

			b = data[offset++];
			value |= (long)(b & 0x7F) << shift;
			more = (b & 0x80) != 0;
		}

		if ( value > int.MaxValue ) throw new InvalidDataException( "Variable length integer is out of range." );
		return negative ? -(int)value : (int)value;
	}
}
