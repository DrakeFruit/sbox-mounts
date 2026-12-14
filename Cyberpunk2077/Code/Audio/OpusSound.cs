using System.Buffers.Binary;

namespace Cyberpunk2077;

// Each sound is a RIFF file holding an Ogg Opus stream at an offset in one of the sfx_container_N.opuspak files.
internal sealed class OpusInfo
{
	public const string Path = @"base\sound\soundbanks\sfx_container.opusinfo";

	public readonly record struct Entry( uint Id, int Pak, int Offset, int Size );

	public required Entry[] Entries { get; init; }

	public required Dictionary<uint, uint[]> EventSounds { get; init; }

	public static string PakPath( int pak ) => $@"base\sound\soundbanks\sfx_container_{pak}.opuspak";

	// Layout: "SND ", 8 unknown bytes, sound count N, event table length M in words, then the arrays
	// id u32[N], pak u16[N], offset u32[N], RIFF header size u16[N], RIFF size u32[N], decoded size u32[N],
	// and the event table: M words of (event id, sound count, source ids...).
	public static OpusInfo Read( ReadOnlySpan<byte> data )
	{
		if ( data.Length < 20 || !data[..4].SequenceEqual( "SND "u8 ) )
			throw new InvalidDataException( "Not an opusinfo file." );

		var count = BinaryPrimitives.ReadInt32LittleEndian( data[12..] );
		var eventWords = BinaryPrimitives.ReadInt32LittleEndian( data[16..] );
		if ( count < 0 || eventWords < 0 || 20 + 20L * count + 4L * eventWords != data.Length )
			throw new InvalidDataException( "Unexpected opusinfo layout." );

		var ids = data.Slice( 20, 4 * count );
		var paks = data.Slice( 20 + 4 * count, 2 * count );
		var offsets = data.Slice( 20 + 6 * count, 4 * count );
		var sizes = data.Slice( 20 + 12 * count, 4 * count );

		var entries = new Entry[count];
		for ( var i = 0; i < count; i++ )
		{
			entries[i] = new Entry(
				BinaryPrimitives.ReadUInt32LittleEndian( ids[(i * 4)..] ),
				BinaryPrimitives.ReadUInt16LittleEndian( paks[(i * 2)..] ),
				BinaryPrimitives.ReadInt32LittleEndian( offsets[(i * 4)..] ),
				BinaryPrimitives.ReadInt32LittleEndian( sizes[(i * 4)..] ) );
		}

		var table = data.Slice( 20 + 20 * count, 4 * eventWords );
		var events = new Dictionary<uint, uint[]>();
		for ( var word = 0; word + 2 <= eventWords; )
		{
			var id = BinaryPrimitives.ReadUInt32LittleEndian( table[(word * 4)..] );
			var sounds = BinaryPrimitives.ReadInt32LittleEndian( table[(word * 4 + 4)..] );
			if ( sounds < 0 || word + 2L + sounds > eventWords ) throw new InvalidDataException( "Truncated opusinfo event table." );

			var list = new uint[sounds];
			for ( var i = 0; i < sounds; i++ )
				list[i] = BinaryPrimitives.ReadUInt32LittleEndian( table[((word + 2 + i) * 4)..] );

			events[id] = list;
			word += 2 + sounds;
		}

		return new OpusInfo { Entries = entries, EventSounds = events };
	}
}

internal sealed class OpusSoundLoader( OpusInfo.Entry entry ) : ResourceLoader<GameMount>
{
	protected override object Load()
	{
		var pakPath = OpusInfo.PakPath( entry.Pak );
		var pak = Host.Archives.ReadFile( pakPath ) ?? throw new FileNotFoundException( $"{pakPath} isn't in the archives." );
		if ( entry.Offset < 0 || entry.Size <= 0 || (long)entry.Offset + entry.Size > pak.Length )
			throw new InvalidDataException( $"Sound {entry.Id} lies outside {pakPath}." );

		var packets = OggOpus.ReadPackets( pak.AsMemory( entry.Offset, entry.Size ), out var channels );
		return SoundFile.FromOpusPackets( Path, channels, packets );
	}
}

internal static class OggOpus
{
	public static List<ReadOnlyMemory<byte>> ReadPackets( ReadOnlyMemory<byte> riff, out int channels )
	{
		var stream = DataChunk( riff );
		var packets = Packets( stream );

		if ( packets.Count < 2 || !packets[0].Span.StartsWith( "OpusHead"u8 ) || packets[0].Length < 19 || !packets[1].Span.StartsWith( "OpusTags"u8 ) )
			throw new InvalidDataException( "Not an Ogg Opus stream." );

		var head = packets[0].Span;
		channels = head[9];
		if ( head[18] != 0 || channels is not (1 or 2) )
			throw new NotSupportedException( $"{channels}-channel Opus (mapping family {head[18]}) isn't supported." );

		packets.RemoveRange( 0, 2 );
		if ( packets.Count == 0 ) throw new InvalidDataException( "Opus stream has no audio." );

		return packets;
	}

	static ReadOnlyMemory<byte> DataChunk( ReadOnlyMemory<byte> riff )
	{
		var span = riff.Span;
		if ( span.Length < 12 || !span[..4].SequenceEqual( "RIFF"u8 ) )
			throw new InvalidDataException( "Opus sound isn't a RIFF file." );

		for ( var offset = 12; offset + 8 <= span.Length; )
		{
			var size = (int)Math.Min( BinaryPrimitives.ReadUInt32LittleEndian( span[(offset + 4)..] ), (uint)(span.Length - offset - 8) );
			if ( span.Slice( offset, 4 ).SequenceEqual( "data"u8 ) ) return riff.Slice( offset + 8, size );

			offset += 8 + size + (size & 1);
		}

		throw new InvalidDataException( "Opus sound has no data chunk." );
	}

	// Packets within a page reference the stream; the rare packet continued across pages is copied.
	static List<ReadOnlyMemory<byte>> Packets( ReadOnlyMemory<byte> stream )
	{
		var span = stream.Span;
		var packets = new List<ReadOnlyMemory<byte>>();
		List<byte> continued = null;

		for ( var page = 0; page < span.Length; )
		{
			if ( page + 27 > span.Length || !span.Slice( page, 4 ).SequenceEqual( "OggS"u8 ) )
				throw new InvalidDataException( "Corrupt Ogg page." );

			var segments = span[page + 26];
			var body = page + 27 + segments;
			if ( body > span.Length ) throw new InvalidDataException( "Truncated Ogg page." );

			var start = body;
			var length = 0;
			for ( var i = 0; i < segments; i++ )
			{
				var lace = span[page + 27 + i];
				length += lace;
				if ( lace == 255 ) continue;

				if ( start + length > span.Length ) throw new InvalidDataException( "Truncated Ogg page." );

				if ( continued is not null )
				{
					continued.AddRange( span.Slice( start, length ).ToArray() );
					packets.Add( continued.ToArray() );
					continued = null;
				}
				else if ( length > 0 )
				{
					packets.Add( stream.Slice( start, length ) );
				}

				start += length;
				length = 0;
			}

			if ( length > 0 )
			{
				if ( start + length > span.Length ) throw new InvalidDataException( "Truncated Ogg page." );

				continued ??= [];
				continued.AddRange( span.Slice( start, length ).ToArray() );
				start += length;
			}

			page = start;
		}

		return packets;
	}
}
