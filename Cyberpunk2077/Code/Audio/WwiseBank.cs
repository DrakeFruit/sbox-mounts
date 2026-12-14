using System.Buffers.Binary;

namespace Cyberpunk2077;

// Reads the HIRC chunk of a version 150 soundbank. Streamed sources are the .wem files named by their source id.
internal static class WwiseBank
{
	public const uint PcmPlugin = 0x00010001;
	public const uint VorbisPlugin = 0x00040001;

	// Low bits of a plugin id that mark a codec (an audio file rather than a generated source)
	const uint CodecPluginType = 1;

	const byte SoundObject = 2;
	const byte ActionObject = 3;
	const byte EventObject = 4;
	const byte RandomSequenceObject = 5;
	const byte SwitchObject = 6;
	const byte BlendObject = 9;
	const byte MusicTrackObject = 11;
	const int MusicTrackSourceSize = 14;

	const ushort PlayAction = 0x0403;

	public readonly record struct Source( uint Id, uint Plugin );

	public sealed class Node
	{
		public uint Source { get; init; }
		public bool Layered { get; init; }
		public List<uint> Children { get; } = [];
	}

	public sealed record Hierarchy( Dictionary<uint, uint[]> Events, Dictionary<uint, Node> Nodes );

	delegate void ObjectReader( byte type, ReadOnlySpan<byte> body );

	// A sound's body starts with its source (plugin u32, stream type u8, source id u32); a music track's with flags u8
	// and a source count u32, followed by 14-byte sources of the same shape.
	public static List<Source> Sources( ReadOnlySpan<byte> bank )
	{
		var sources = new List<Source>();
		ReadObjects( bank, ( type, body ) =>
		{
			if ( type == SoundObject && body.Length >= 13 )
			{
				sources.Add( ReadSource( body[4..] ) );
			}
			else if ( type == MusicTrackObject && body.Length >= 9 )
			{
				var trackSources = BinaryPrimitives.ReadUInt32LittleEndian( body[5..] );
				for ( var s = 0; s < trackSources && 9 + (s + 1) * MusicTrackSourceSize <= body.Length; s++ )
					sources.Add( ReadSource( body[(9 + s * MusicTrackSourceSize)..] ) );
			}
		} );

		return sources;
	}

	// An event lists its actions (a u8 count and their ids), and an action its type u16 and target id u32. A sound's
	// node parameters follow its 14-byte source; a container's start its body. A sound only takes part if its source is
	// a codec's: generated sources carry parameters of their own, which this doesn't read.
	public static Hierarchy Events( ReadOnlySpan<byte> bank )
	{
		var events = new Dictionary<uint, uint[]>();
		var plays = new Dictionary<uint, uint>();
		var nodes = new Dictionary<uint, Node>();
		var parents = new List<(uint Child, uint Parent)>();

		ReadObjects( bank, ( type, body ) =>
		{
			if ( body.Length < 4 ) return;
			var id = BinaryPrimitives.ReadUInt32LittleEndian( body );

			switch ( type )
			{
				case EventObject when body.Length >= 5 && body.Length >= 5 + body[4] * 4:
					var actions = new uint[body[4]];
					for ( var i = 0; i < actions.Length; i++ )
						actions[i] = BinaryPrimitives.ReadUInt32LittleEndian( body[(5 + i * 4)..] );

					events[id] = actions;
					break;

				case ActionObject when body.Length >= 10 && BinaryPrimitives.ReadUInt16LittleEndian( body[4..] ) == PlayAction:
					plays[id] = BinaryPrimitives.ReadUInt32LittleEndian( body[6..] );
					break;

				case SoundObject when body.Length >= 18 && (BinaryPrimitives.ReadUInt32LittleEndian( body[4..] ) & 0xF) == CodecPluginType:
					nodes[id] = new Node { Source = BinaryPrimitives.ReadUInt32LittleEndian( body[9..] ) };
					parents.Add( (id, ParentOf( body[18..] )) );
					break;

				case RandomSequenceObject or SwitchObject or BlendObject:
					nodes[id] = new Node { Layered = type == BlendObject };
					parents.Add( (id, ParentOf( body[4..] )) );
					break;
			}
		} );

		foreach ( var (child, parent) in parents )
			if ( nodes.TryGetValue( parent, out var node ) ) node.Children.Add( child );

		var played = new Dictionary<uint, uint[]>();
		foreach ( var (id, actions) in events )
		{
			var targets = actions.Where( plays.ContainsKey ).Select( a => plays[a] ).Distinct().ToArray();
			if ( targets.Length > 0 ) played[id] = targets;
		}

		return new Hierarchy( played, nodes );
	}

	// Parameters: effects override u8, effect count u8 then a bypass mask u8 and 7 bytes per effect if any, metadata
	// override u8, metadata count u8 and 6 bytes each, output bus u32, then the parent u32. 0 if they run past the end.
	static uint ParentOf( ReadOnlySpan<byte> parameters )
	{
		if ( parameters.Length < 2 ) return 0;

		var offset = 2;
		if ( parameters[1] is > 0 and var effects ) offset += 1 + effects * 7;
		if ( offset + 2 > parameters.Length ) return 0;

		offset += 2 + parameters[offset + 1] * 6 + 4;
		return offset + 4 <= parameters.Length ? BinaryPrimitives.ReadUInt32LittleEndian( parameters[offset..] ) : 0;
	}

	// HIRC: an object count, then objects of (type u8, size u32, body), the body starting with the object's id u32.
	static void ReadObjects( ReadOnlySpan<byte> bank, ObjectReader read )
	{
		for ( var chunk = 0; chunk + 8 <= bank.Length; )
		{
			var size = (int)Math.Min( BinaryPrimitives.ReadUInt32LittleEndian( bank[(chunk + 4)..] ), (uint)(bank.Length - chunk - 8) );
			if ( bank.Slice( chunk, 4 ).SequenceEqual( "HIRC"u8 ) && size >= 4 )
			{
				var hirc = bank.Slice( chunk + 8, size );
				var count = BinaryPrimitives.ReadUInt32LittleEndian( hirc );
				var offset = 4;
				for ( var i = 0; i < count && offset + 5 <= hirc.Length; i++ )
				{
					var type = hirc[offset];
					var objectSize = (int)Math.Min( BinaryPrimitives.ReadUInt32LittleEndian( hirc[(offset + 1)..] ), (uint)(hirc.Length - offset - 5) );
					read( type, hirc.Slice( offset + 5, objectSize ) );
					offset += 5 + objectSize;
				}
			}

			chunk += 8 + size;
		}
	}

	static Source ReadSource( ReadOnlySpan<byte> source ) => new(
		BinaryPrimitives.ReadUInt32LittleEndian( source[5..] ),
		BinaryPrimitives.ReadUInt32LittleEndian( source ) );
}
