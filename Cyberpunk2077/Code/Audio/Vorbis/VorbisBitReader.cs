namespace Cyberpunk2077;

// A read that would run past the end of the packet returns zero, consumes the rest and latches EndOfPacket.
internal ref struct VorbisBitReader
{
	readonly ReadOnlySpan<byte> _data;
	readonly long _bitLength;
	long _position;

	public bool EndOfPacket { get; private set; }

	public VorbisBitReader( ReadOnlySpan<byte> data )
	{
		_data = data;
		_bitLength = (long)data.Length * 8;
	}

	public long BitsRemaining => _bitLength - _position;

	public uint Read( int count )
	{
		if ( count == 0 )
			return 0;

		if ( count > BitsRemaining )
		{
			MarkEndOfPacket();
			return 0;
		}

		var value = Peek( count );
		_position += count;
		return value;
	}

	public bool ReadBit() => Read( 1 ) != 0;

	public uint Peek( int count )
	{
		if ( count == 0 )
			return 0;

		var byteIndex = (int)(_position >> 3);
		var shift = (int)(_position & 7);

		ulong bits = 0;
		for ( var i = 0; i < 5; i++ )
		{
			var index = byteIndex + i;
			if ( index >= _data.Length )
				break;

			bits |= (ulong)_data[index] << (i * 8);
		}

		return (uint)((bits >> shift) & ((1UL << count) - 1));
	}

	public bool Skip( int count )
	{
		if ( count > BitsRemaining )
		{
			MarkEndOfPacket();
			return false;
		}

		_position += count;
		return true;
	}

	public void MarkEndOfPacket()
	{
		_position = _bitLength;
		EndOfPacket = true;
	}

	public static int ILog( long value )
	{
		var bits = 0;
		while ( value > 0 )
		{
			bits++;
			value >>= 1;
		}

		return bits;
	}
}
