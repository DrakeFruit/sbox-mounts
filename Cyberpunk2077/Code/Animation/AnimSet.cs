using Cyberpunk2077.Red;
using System.Buffers.Binary;

namespace Cyberpunk2077;

// Clip bytes are usually a range of one of the set's data chunks (the buffer's dataAddress), else an inline buffer
// that may be compressed on its own. Event times are frames at EventFrameRate.
internal sealed class AnimSet
{
	const uint NoChunk = uint.MaxValue;
	const float EventFrameRate = 30;

	readonly Dictionary<string, RedObject> _entries;
	readonly IReadOnlyList<RedObject> _chunks;

	AnimSet( Dictionary<string, RedObject> entries, IReadOnlyList<RedObject> chunks, RedResourceRef rig )
	{
		_entries = entries;
		_chunks = chunks;
		Rig = rig;
	}

	public RedResourceRef Rig { get; }

	public IEnumerable<string> Names => _entries.Keys;

	public bool Contains( string name ) => name is not null && _entries.ContainsKey( name );

	// Without decoding the clip; 0 for a clip the set lacks
	public float Duration( string name ) => !Contains( name ) ? 0 : _entries[name].Object( "animation" ) is { } animation
		? animation.Float( "duration", animation.Object( "animBuffer" )?.Float( "duration" ) ?? 0 ) : 0;

	public static AnimSet Read( RedObject set )
	{
		if ( set?.Type != "animAnimSet" ) throw new InvalidDataException( $"Expected an animAnimSet, not {set?.Type ?? "nothing"}." );

		var entries = new Dictionary<string, RedObject>( StringComparer.Ordinal );
		foreach ( var entry in set.Objects( "animations" ) )
		{
			if ( entry.Object( "animation" )?.String( "name" ) is { Length: > 0 } name )
				entries.TryAdd( name, entry );
		}

		return new AnimSet( entries, set.Objects( "animationDataChunks" ).ToList(), set.Ref( "rig" ) );
	}

	public IEnumerable<(float Time, string Event)> Sounds( string name ) => !Contains( name ) ? [] : _entries[name]
		.Object( "events" )?.Objects( "events" )
		.Where( e => e.Type == "animAnimEvent_Sound" && e.String( "eventName" ) is { Length: > 0 } )
		.Select( e => (e.Integer( "startFrame" ) / EventFrameRate, e.String( "eventName" )) ) ?? [];

	// Seconds into the clip and for how long a phase (startup, active, recover) of an attack lasts
	public (float Start, float Length)? Phase( string name, string phase )
	{
		var entry = !Contains( name ) ? null : _entries[name].Object( "events" )?.Objects( "events" )
			.FirstOrDefault( e => e.Type == "animAnimEvent_Phase" && e.String( "eventName" ) == phase );

		return entry is null ? null : (entry.Integer( "startFrame" ) / EventFrameRate, entry.Integer( "durationInFrames" ) / EventFrameRate);
	}

	public AnimClip Decode( string name, AnimRig rig )
	{
		if ( !Contains( name ) ) return null;

		var animation = _entries[name].Object( "animation" );
		var buffer = animation.Object( "animBuffer" ) ?? throw new InvalidDataException( $"Clip {name} has no buffer." );
		var duration = animation.Float( "duration", buffer.Float( "duration" ) );
		var additive = animation.String( "animationType" ) is "Additive" or "AdditiveWithoutFirstFrame";
		var data = Data( buffer, name );

		var frames = buffer.Type switch
		{
			"animAnimationBufferCompressed" => CompressedAnimation.Decode( buffer, data, rig, duration, additive ),
			"animAnimationBufferSimd" => SimdAnimation.Decode( buffer, data, rig, additive ),
			_ => throw new NotSupportedException( $"Clip {name} is a {buffer.Type}." ),
		};

		return new AnimClip( name, duration, additive, frames );
	}

	byte[] Data( RedObject buffer, string name )
	{
		if ( buffer.Object( "dataAddress" ) is { } address && (uint)address.Integer( "unkIndex" ) is var index && index != NoChunk )
		{
			var chunk = index < _chunks.Count ? _chunks[(int)index].Buffer( "buffer" )?.Data : null;
			var offset = address.Integer( "fsetInBytes" );
			var size = address.Integer( "zeInBytes" );
			if ( chunk is null || offset < 0 || size < 0 || offset + size > chunk.Length )
				throw new InvalidDataException( $"Clip {name} points outside its data chunks." );

			return chunk.AsSpan( (int)offset, (int)size ).ToArray();
		}

		var inline = (buffer.Buffer( "inplaceCompressedBuffer" ) ?? buffer.Buffer( "defferedBuffer" ))?.Data
			?? throw new InvalidDataException( $"Clip {name} has no data." );

		return Kark.IsCompressed( inline ) ? Kark.Decompress( inline, (int)BinaryPrimitives.ReadUInt32LittleEndian( inline.AsSpan( 4 ) ) ) : inline;
	}
}
