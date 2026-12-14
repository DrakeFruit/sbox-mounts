using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.CompilerServices;

namespace Cyberpunk2077;

internal sealed partial class KrakenDecoder
{
	// Reads bits most significant first, from the start of a range forwards or from its end backwards.
	ref struct MsbBits
	{
		readonly ReadOnlySpan<byte> data;
		readonly bool backward;
		ulong window; // unread bits, left aligned
		int available; // valid bits in window
		int loaded; // bytes moved into window

		public MsbBits( ReadOnlySpan<byte> data, bool backward = false )
		{
			this.data = data;
			this.backward = backward;
			window = 0;
			available = 0;
			loaded = 0;
		}

		public readonly int BytesUsed => (loaded * 8 - available + 7) >> 3;

		void Refill()
		{
			if ( loaded + 8 <= data.Length )
			{
				// Bits past the counted bytes are real data too; the next refill ORs in the same values.
				window |= (backward
					? BinaryPrimitives.ReadUInt64LittleEndian( data.Slice( data.Length - loaded - 8 ) )
					: BinaryPrimitives.ReadUInt64BigEndian( data.Slice( loaded ) )) >> available;
				int bytes = (63 - available) >> 3;
				loaded += bytes;
				available += bytes * 8;
				return;
			}

			while ( available <= 56 )
			{
				int i = loaded++;
				ulong b = i < data.Length ? data[backward ? data.Length - 1 - i : i] : 0u;
				window |= b << (56 - available);
				available += 8;
			}
		}

		[MethodImpl( MethodImplOptions.AggressiveInlining )]
		public uint Read( int count )
		{
			if ( count == 0 ) return 0;
			if ( available < count ) Refill();
			var value = (uint)(window >> (64 - count));
			window <<= count;
			available -= count;
			return value;
		}

		// Zero bits before the next set bit, without consuming them. Exact up to 56.
		public int LeadingZeros()
		{
			if ( available < 57 ) Refill();
			return Math.Min( BitOperations.LeadingZeroCount( window ), available );
		}

		public int ReadUnary()
		{
			int zeros = LeadingZeros();
			if ( zeros > 32 ) throw Corrupt( "Golomb-Rice value out of range" );
			window <<= zeros + 1;
			available -= zeros + 1;
			return zeros;
		}

		public uint ReadAfterZeros( int zeros, int count )
		{
			Read( zeros );
			return Read( count );
		}
	}

	// Reads bits least significant first, from the start of a range forwards or from its end backwards.
	ref struct LsbBits
	{
		readonly ReadOnlySpan<byte> data;
		readonly bool backward;
		ulong window; // unread bits, right aligned
		int available;
		int loaded;

		public LsbBits( ReadOnlySpan<byte> data, bool backward = false )
		{
			this.data = data;
			this.backward = backward;
			window = 0;
			available = 0;
			loaded = 0;
		}

		public readonly int BytesUsed => (loaded * 8 - available + 7) >> 3;

		void Refill()
		{
			if ( loaded + 8 <= data.Length )
			{
				window |= (backward
					? BinaryPrimitives.ReadUInt64BigEndian( data.Slice( data.Length - loaded - 8 ) )
					: BinaryPrimitives.ReadUInt64LittleEndian( data.Slice( loaded ) )) << available;
				int bytes = (63 - available) >> 3;
				loaded += bytes;
				available += bytes * 8;
				return;
			}

			while ( available <= 56 )
			{
				int i = loaded++;
				ulong b = i < data.Length ? data[backward ? data.Length - 1 - i : i] : 0u;
				window |= b << available;
				available += 8;
			}
		}

		[MethodImpl( MethodImplOptions.AggressiveInlining )]
		public uint Read( int count )
		{
			if ( available < count ) Refill();
			var value = (uint)(window & ((1UL << count) - 1));
			window >>= count;
			available -= count;
			return value;
		}

		[MethodImpl( MethodImplOptions.AggressiveInlining )]
		public byte Decode( ReadOnlySpan<ushort> table )
		{
			if ( available < 11 ) Refill();
			int entry = table[(int)window & 0x7FF];
			int length = entry >> 8;
			window >>= length;
			available -= length;
			return (byte)entry;
		}
	}
}
