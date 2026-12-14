using Cyberpunk2077.Red;
using System.Buffers.Binary;

namespace Cyberpunk2077;

// Bones are padded to a multiple of four (extra joints left out) and stored in blocks of four, each component of the
// block together (xxxx yyyy zzzz). Layout, in order:
//  - rotations per frame and block: with quantizationBits, three components of that many bits packed back to back
//    (0..max -> -1..1, w positive), padded to 16 bytes; else four floats per component
//  - translations of the animated bones: per frame, blocks of three floats per component
//  - scales: one float4 if constant, else per frame and bone block (skipped)
//  - float tracks: one float if constant, else per frame a float per track padded to four (skipped)
//  - constant translations (float3 each), their int16 bone indices, then the animated translations' bone indices (-1 pads)
// Bones with neither keep the reference translation.
internal static class SimdAnimation
{
	public static Transform[][] Decode( RedObject buffer, ReadOnlySpan<byte> data, AnimRig rig, bool additive )
	{
		var frameCount = (int)buffer.Integer( "numFrames" );
		var joints = (int)buffer.Integer( "numJoints" );
		var padded = (joints - (int)buffer.Integer( "numExtraJoints" ) + 3) & ~3;
		var tracks = (int)buffer.Integer( "numTracks" );
		var bits = (int)buffer.Integer( "quantizationBits" );
		var copied = (int)buffer.Integer( "numTranslationsToCopy" );
		var evaluated = (int)buffer.Integer( "numTranslationsToEvalAlignedToSimd" );
		if ( frameCount < 1 || padded < 0 || bits > 16 || evaluated % 4 != 0 )
			throw new InvalidDataException( $"SIMD clip has {frameCount} frames, {joints} joints, {bits} bit rotations and {evaluated} translations." );

		var reader = new Reader( data );
		var rotations = bits > 0 ? ReadQuantizedRotations( ref reader, frameCount, padded, bits ) : ReadRotations( ref reader, frameCount, padded );

		var animated = reader.Floats( frameCount * evaluated * 3 );
		reader.Skip( buffer.Bool( "isScaleConstant" ) ? 16 : frameCount * padded * 3 * 4 );
		if ( tracks > 0 ) reader.Skip( buffer.Bool( "isTrackConstant" ) ? 4 : frameCount * ((tracks + 3) & ~3) * 4 );

		var constant = reader.Floats( copied * 3 );
		var constantBones = reader.Shorts( copied );
		var animatedBones = reader.Shorts( evaluated );

		var frames = new Transform[frameCount][];
		for ( var f = 0; f < frameCount; f++ )
		{
			var pose = frames[f] = new Transform[rig.Count];
			for ( var b = 0; b < pose.Length; b++ )
			{
				var rest = additive ? AnimClip.Identity : rig.Reference[b];
				pose[b] = new Transform( rest.Position, b < Math.Min( joints, padded ) ? rotations[f * padded + b] : rest.Rotation );
			}

			for ( var i = 0; i < copied; i++ )
				SetPosition( pose, constantBones[i], new Vector3( constant[i * 3], constant[i * 3 + 1], constant[i * 3 + 2] ) );

			var frame = animated.AsSpan( f * evaluated * 3, evaluated * 3 );
			for ( var block = 0; block < evaluated; block += 4 )
			{
				for ( var lane = 0; lane < 4; lane++ )
				{
					var at = block * 3 + lane;
					SetPosition( pose, animatedBones[block + lane], new Vector3( frame[at], frame[at + 4], frame[at + 8] ) );
				}
			}
		}

		return frames;
	}

	static void SetPosition( Transform[] pose, int bone, Vector3 position )
	{
		if ( bone >= 0 && bone < pose.Length )
			pose[bone] = pose[bone].WithPosition( position );
	}

	static Rotation[] ReadQuantizedRotations( ref Reader reader, int frameCount, int padded, int bits )
	{
		var values = frameCount * padded * 3;
		var mask = (1u << bits) - 1;
		var data = reader.Take( ((values + 3) & ~3) * bits / 8 + 15 & ~15 );

		var rotations = new Rotation[frameCount * padded];
		for ( var f = 0; f < frameCount; f++ )
		{
			for ( var block = 0; block < padded; block += 4 )
			{
				var start = (f * padded + block) * 3;
				for ( var lane = 0; lane < 4; lane++ )
				{
					var packed = new Vector3( Value( start + lane ), Value( start + 4 + lane ), Value( start + 8 + lane ) );
					rotations[f * padded + block + lane] = PackedRotation.Unpack( packed );
				}
			}
		}

		return rotations;

		float Value( int index )
		{
			var bit = index * bits;
			var word = 0u;
			for ( var k = 0; k < 4 && bit / 8 + k < data.Length; k++ )
				word |= (uint)data[bit / 8 + k] << (8 * k);

			return ((word >> (bit % 8)) & mask) / (float)mask * 2 - 1;
		}
	}

	static Rotation[] ReadRotations( ref Reader reader, int frameCount, int padded )
	{
		var floats = reader.Floats( frameCount * padded * 4 );
		var rotations = new Rotation[frameCount * padded];
		for ( var f = 0; f < frameCount; f++ )
		{
			for ( var block = 0; block < padded; block += 4 )
			{
				var start = (f * padded + block) * 4;
				for ( var lane = 0; lane < 4; lane++ )
					rotations[f * padded + block + lane] = new Rotation( floats[start + lane], floats[start + 4 + lane], floats[start + 8 + lane], floats[start + 12 + lane] ).Normal;
			}
		}

		return rotations;
	}

	ref struct Reader
	{
		readonly ReadOnlySpan<byte> _data;
		int _position;

		public Reader( ReadOnlySpan<byte> data ) => _data = data;

		public byte[] Take( int count )
		{
			if ( count < 0 || count > _data.Length - _position )
				throw new InvalidDataException( $"SIMD clip needs {count} more bytes but has {_data.Length - _position}." );

			var bytes = _data.Slice( _position, count ).ToArray();
			_position += count;
			return bytes;
		}

		public void Skip( int count ) => Take( count );

		public float[] Floats( int count )
		{
			var bytes = Take( count * 4 );
			var floats = new float[count];
			for ( var i = 0; i < count; i++ )
				floats[i] = BinaryPrimitives.ReadSingleLittleEndian( bytes.AsSpan( i * 4 ) );

			return floats;
		}

		public short[] Shorts( int count )
		{
			var bytes = Take( count * 2 );
			var shorts = new short[count];
			for ( var i = 0; i < count; i++ )
				shorts[i] = BinaryPrimitives.ReadInt16LittleEndian( bytes.AsSpan( i * 2 ) );

			return shorts;
		}
	}
}
