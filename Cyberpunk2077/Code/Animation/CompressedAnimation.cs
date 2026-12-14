using Cyberpunk2077.Red;
using System.Buffers.Binary;

namespace Cyberpunk2077;

// Five runs of keys, counts from the buffer object. Animated: u16 time (fraction of duration), u16 key bits, three
// u16 values mapping 0..65535 to -1..1. Raw: the same with three floats. Constant: u16 key bits, u16 time, three
// floats. The two track-key runs (float tracks such as camera FOV) aren't decoded. Key bits: bone index in the low
// 13, channel above (0 translation, 1 rotation, 2 scale), rotation's w sign in the top bit. Scales aren't decoded.
internal static class CompressedAnimation
{
	enum Layout { Quantized, Raw, Constant }

	const int QuantizedKeySize = 10;
	const int FloatKeySize = 16;

	sealed class Tracks
	{
		public Tracks( int bones )
		{
			Translations = new List<(float, Vector3)>[bones];
			Rotations = new List<(float, Rotation)>[bones];
		}

		public readonly List<(float Time, Vector3 Value)>[] Translations;
		public readonly List<(float Time, Rotation Value)>[] Rotations;
	}

	public static Transform[][] Decode( RedObject buffer, ReadOnlySpan<byte> data, AnimRig rig, float duration, bool additive )
	{
		var tracks = new Tracks( rig.Count );
		var position = 0;
		Read( data, ref position, buffer.Integer( "numAnimKeys" ), Layout.Quantized, duration, tracks );
		Read( data, ref position, buffer.Integer( "numAnimKeysRaw" ), Layout.Raw, duration, tracks );
		Read( data, ref position, buffer.Integer( "numConstAnimKeys" ), Layout.Constant, duration, tracks );

		foreach ( var list in tracks.Translations ) list?.Sort( ( a, b ) => a.Time.CompareTo( b.Time ) );
		foreach ( var list in tracks.Rotations ) list?.Sort( ( a, b ) => a.Time.CompareTo( b.Time ) );

		var frames = new Transform[Math.Max( 2, (int)buffer.Integer( "numFrames" ) )][];
		for ( var f = 0; f < frames.Length; f++ )
		{
			var time = duration * f / (frames.Length - 1);
			var pose = frames[f] = new Transform[rig.Count];
			for ( var b = 0; b < pose.Length; b++ )
			{
				var rest = additive ? AnimClip.Identity : rig.Reference[b];
				pose[b] = new Transform(
					tracks.Translations[b] is { } t ? Sample( t, time, ( x, y, s ) => Vector3.Lerp( x, y, s ) ) : rest.Position,
					tracks.Rotations[b] is { } r ? Sample( r, time, ( x, y, s ) => Rotation.Slerp( x, y, s ) ) : rest.Rotation );
			}
		}

		return frames;
	}

	static void Read( ReadOnlySpan<byte> data, ref int position, long count, Layout layout, float duration, Tracks tracks )
	{
		var size = layout == Layout.Quantized ? QuantizedKeySize : FloatKeySize;
		if ( count < 0 || count * size > data.Length - position )
			throw new InvalidDataException( $"Compressed clip needs {count} {layout} keys but has {data.Length - position} bytes left." );

		for ( var i = 0; i < count; i++, position += size )
		{
			var key = data.Slice( position, size );
			var (timeOffset, bitsOffset) = layout == Layout.Constant ? (2, 0) : (0, 2);
			var time = BinaryPrimitives.ReadUInt16LittleEndian( key[timeOffset..] ) / (float)ushort.MaxValue * duration;
			var bits = BinaryPrimitives.ReadUInt16LittleEndian( key[bitsOffset..] );

			var value = layout == Layout.Quantized
				? new Vector3( Unit( key, 4 ), Unit( key, 6 ), Unit( key, 8 ) )
				: new Vector3( Float( key, 4 ), Float( key, 8 ), Float( key, 12 ) );

			var bone = bits & 0x1FFF;
			if ( bone >= tracks.Translations.Length ) continue;

			switch ( (bits >> 13) & 3 )
			{
				case 0:
					(tracks.Translations[bone] ??= []).Add( (time, value) );
					break;
				case 1:
					(tracks.Rotations[bone] ??= []).Add( (time, PackedRotation.Unpack( value, (bits & 0x8000) != 0 )) );
					break;
			}
		}
	}

	static T Sample<T>( List<(float Time, T Value)> keys, float time, Func<T, T, float, T> lerp )
	{
		if ( time <= keys[0].Time ) return keys[0].Value;

		for ( var i = 1; i < keys.Count; i++ )
		{
			if ( time > keys[i].Time ) continue;

			var (a, b) = (keys[i - 1], keys[i]);
			var span = b.Time - a.Time;
			return span > 0 ? lerp( a.Value, b.Value, (time - a.Time) / span ) : b.Value;
		}

		return keys[^1].Value;
	}

	static float Unit( ReadOnlySpan<byte> data, int offset ) => BinaryPrimitives.ReadUInt16LittleEndian( data[offset..] ) / (float)ushort.MaxValue * 2 - 1;

	static float Float( ReadOnlySpan<byte> data, int offset ) => BinaryPrimitives.ReadSingleLittleEndian( data[offset..] );
}
