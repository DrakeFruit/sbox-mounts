using Cyberpunk2077.Red;
using System.Text;

namespace Cyberpunk2077;

internal static class SoundCatalog
{
	const string EventsMetadataPath = @"base\sound\event\eventsmetadata.json";

	// locVoLanguageDataMap, listing every language's voice-over maps
	const ulong VoiceLanguagesHash = 0x9324CFA977B76A28;

	const string EffectsBank = @"base\sound\soundbanks\sfx_container.bnk";

	// The other banks only hold plugin data and events, and together weigh over 400 MB.
	static readonly string[] MediaBanks =
	[
		@"base\sound\soundbanks\cp_music.bnk",
		@"base\sound\soundbanks\radio.bnk",
		EffectsBank,
	];

	static readonly string[] VoiceLanguages = ["common", "en-us"];
	static readonly string[] VoiceMapSuffixes = ["", "_1", "_helmet", "_holocall", "_rewinded"];

	readonly record struct Sound( string Path, ResourceLoader Loader, uint Source = 0 );

	public static void Register( GameMount mount, MountContext context )
	{
		var eventNames = ReadEventNames( mount );
		var groups = new (string Name, Func<GameMount, List<Sound>> Discover)[]
		{
			("sound effects", m => DiscoverEffects( m, eventNames )),
			("streamed media", DiscoverMedia),
			("voice-over", DiscoverVoice),
		};

		var found = new List<Sound>[groups.Length];
		var errors = new Exception[groups.Length];
		Sandbox.Utility.Parallel.For( 0, groups.Length, i =>
		{
			try
			{
				found[i] = groups[i].Discover( mount );
			}
			catch ( Exception e )
			{
				errors[i] = e;
			}
		} );

		var registered = new HashSet<string>( StringComparer.OrdinalIgnoreCase );
		var sources = new Dictionary<uint, ResourceLoader>();
		for ( var i = 0; i < groups.Length; i++ )
		{
			if ( errors[i] is { } error )
			{
				Log.Warning( error, $"Couldn't index Cyberpunk 2077 {groups[i].Name}" );
				context.AddError( $"Couldn't index {groups[i].Name}: {error.Message}" );
				continue;
			}

			foreach ( var sound in found[i] )
			{
				if ( !registered.Add( sound.Path ) ) continue;

				context.Add( ResourceType.Sound, sound.Path, sound.Loader );
				if ( sound.Source != 0 ) sources.TryAdd( sound.Source, sound.Loader );
			}
		}

		try
		{
			mount.SoundEvents = IndexEvents( mount, eventNames, sources );
		}
		catch ( Exception e )
		{
			Log.Warning( e, "Couldn't index Cyberpunk 2077 sound effect events" );
		}

		Log.Info( $"Cyberpunk 2077: registered {registered.Count} sounds ({string.Join( ", ", groups.Select( ( g, i ) => $"{found[i]?.Count ?? 0} {g.Name}" ) )}) and {mount.SoundEvents.Count} sound effect events" );
	}

	static Dictionary<string, SoundCue> IndexEvents( GameMount mount, Dictionary<uint, string> eventNames, Dictionary<uint, ResourceLoader> sources )
	{
		var events = new Dictionary<string, SoundCue>( StringComparer.OrdinalIgnoreCase );
		if ( mount.Archives.ReadFile( EffectsBank ) is not { } bank ) return events;

		var hierarchy = WwiseBank.Events( bank );
		var cues = new Dictionary<uint, SoundCue>();

		SoundCue Cue( uint id )
		{
			if ( cues.TryGetValue( id, out var cue ) ) return cue;
			if ( !hierarchy.Nodes.TryGetValue( id, out var node ) ) return null;

			if ( node.Children.Count == 0 )
				return cues[id] = sources.GetValueOrDefault( node.Source ) is { } sound ? new SoundCue( sound ) : null;

			var children = node.Children.Select( Cue ).OfType<SoundCue>().ToArray();
			return cues[id] = children.Length switch { 0 => null, 1 => children[0], _ => new SoundCue( null, children, node.Layered ) };
		}

		foreach ( var (eventId, targets) in hierarchy.Events )
		{
			if ( !eventNames.TryGetValue( eventId, out var name ) ) continue;

			var layers = targets.Select( Cue ).OfType<SoundCue>().ToArray();
			if ( layers.Length > 0 ) events.TryAdd( name, layers.Length == 1 ? layers[0] : new SoundCue( null, layers, Layered: true ) );
		}

		return events;
	}

	static List<Sound> DiscoverEffects( GameMount mount, Dictionary<uint, string> eventNames )
	{
		if ( mount.Archives.ReadFile( OpusInfo.Path ) is not { } data ) return [];

		var info = OpusInfo.Read( data );

		var paks = new Dictionary<int, bool>();
		var entries = new Dictionary<uint, OpusInfo.Entry>();
		foreach ( var entry in info.Entries )
		{
			if ( !paks.TryGetValue( entry.Pak, out var exists ) )
				paks[entry.Pak] = exists = mount.Archives.Contains( OpusInfo.PakPath( entry.Pak ) );

			if ( exists ) entries.TryAdd( entry.Id, entry );
		}

		var owners = new Dictionary<uint, uint>();
		foreach ( var (eventId, sounds) in info.EventSounds )
		{
			if ( !eventNames.ContainsKey( eventId ) ) continue;

			foreach ( var sound in sounds )
			{
				if ( !entries.ContainsKey( sound ) ) continue;
				if ( !owners.TryGetValue( sound, out var owner ) || IsMoreSpecific( eventId, owner ) )
					owners[sound] = eventId;
			}
		}

		bool IsMoreSpecific( uint a, uint b )
		{
			var difference = info.EventSounds[a].Length - info.EventSounds[b].Length;
			return difference != 0 ? difference < 0 : string.CompareOrdinal( eventNames[a], eventNames[b] ) < 0;
		}

		var result = new List<Sound>( entries.Count );
		var named = new HashSet<uint>();
		var paths = new HashSet<string>( StringComparer.Ordinal );

		foreach ( var (eventId, name) in eventNames.OrderBy( e => e.Value, StringComparer.Ordinal ) )
		{
			if ( !info.EventSounds.TryGetValue( eventId, out var sounds ) ) continue;

			var owned = sounds.Where( s => owners.TryGetValue( s, out var owner ) && owner == eventId ).Distinct().ToArray();
			var folder = name.IndexOf( '_' ) is > 0 and var underscore ? name[..underscore] : "misc";
			var digits = owned.Length.ToString().Length;

			for ( var i = 0; i < owned.Length; i++ )
			{
				var file = owned.Length == 1 ? name : $"{name}_{(i + 1).ToString().PadLeft( digits, '0' )}";
				var path = $"sound/sfx/{folder}/{file}.opus";
				if ( !paths.Add( path ) ) path = $"sound/sfx/{folder}/{file}_{owned[i]}.opus";

				named.Add( owned[i] );
				result.Add( new Sound( path, new OpusSoundLoader( entries[owned[i]] ), owned[i] ) );
			}
		}

		foreach ( var entry in entries.Values )
		{
			if ( !named.Contains( entry.Id ) )
				result.Add( new Sound( $"sound/sfx/{entry.Id}.opus", new OpusSoundLoader( entry ), entry.Id ) );
		}

		return result;
	}

	static Dictionary<uint, string> ReadEventNames( GameMount mount )
	{
		var names = new Dictionary<uint, string>();

		Cr2wFile file;
		try
		{
			file = mount.OpenCr2w( EventsMetadataPath );
		}
		catch ( Exception e )
		{
			Log.Warning( e, $"Couldn't read {EventsMetadataPath}; sound effects are named by id" );
			return names;
		}

		var events = file?.Root?.Object( "root" ) is { Type: "audioAudioEventArray" } root
			? root
			: file?.Objects.FirstOrDefault( o => o.Type == "audioAudioEventArray" );

		foreach ( var metadata in events?.Objects( "events" ) ?? Enumerable.Empty<RedObject>() )
		{
			if ( metadata.String( "redId" ) is not { Length: > 0 } name ) continue;
			names.TryAdd( WwiseId( name ), PathSafe( name ) );
		}

		return names;
	}

	// Wwise's id for a name: 32-bit FNV-1 of the lowercase name
	static uint WwiseId( string name )
	{
		var hash = 2166136261;
		foreach ( var b in Encoding.UTF8.GetBytes( name.ToLowerInvariant() ) )
			hash = (hash * 16777619u) ^ b;

		return hash;
	}

	static string PathSafe( string name )
	{
		var chars = name.ToLowerInvariant().ToCharArray();
		for ( var i = 0; i < chars.Length; i++ )
		{
			if ( !char.IsAsciiLetterOrDigit( chars[i] ) && chars[i] is not ('_' or '-' or '.') )
				chars[i] = '_';
		}

		return new string( chars );
	}

	static List<Sound> DiscoverMedia( GameMount mount )
	{
		var banks = new List<WwiseBank.Source>[MediaBanks.Length];
		Sandbox.Utility.Parallel.For( 0, MediaBanks.Length, i =>
		{
			banks[i] = mount.Archives.ReadFile( MediaBanks[i] ) is { } bank ? WwiseBank.Sources( bank ) : new List<WwiseBank.Source>();
		} );

		var result = new List<Sound>();
		var seen = new HashSet<uint>();
		foreach ( var source in banks.SelectMany( b => b ) )
		{
			if ( source.Plugin is not (WwiseBank.VorbisPlugin or WwiseBank.PcmPlugin) || !seen.Add( source.Id ) ) continue;

			var depotPath = $@"base\sound\soundbanks\media\{source.Id}.wem";
			if ( mount.Archives.Contains( depotPath ) )
				result.Add( new Sound( ResourcePath.ToMountPath( depotPath ), new WemSoundLoader( depotPath ), source.Id ) );
		}

		return result;
	}

	// Each voice-over map's imports are the lines' .wem files; maps of uninstalled languages aren't in the archives.
	static List<Sound> DiscoverVoice( GameMount mount )
	{
		var maps = new HashSet<string>( StringComparer.Ordinal );

		foreach ( var language in VoiceLanguages )
		{
			foreach ( var suffix in VoiceMapSuffixes )
				maps.Add( $@"base\localization\{language}\voiceovermap{suffix}.json" );
		}

		if ( mount.Archives.ReadFile( VoiceLanguagesHash ) is { } languages )
		{
			foreach ( var import in Cr2wFile.ReadImports( languages ) )
			{
				var name = import.Path[(import.Path.LastIndexOf( '\\' ) + 1)..];
				if ( name.StartsWith( "voiceovermap", StringComparison.Ordinal ) && name.EndsWith( ".json", StringComparison.Ordinal ) )
					maps.Add( import.Path );
			}
		}

		var present = maps.Where( mount.Archives.Contains ).Order( StringComparer.Ordinal ).ToArray();
		var lines = new IReadOnlyList<RedImport>[present.Length];
		Sandbox.Utility.Parallel.For( 0, present.Length, i =>
		{
			lines[i] = mount.Archives.ReadFile( present[i] ) is { } map ? Cr2wFile.ReadImports( map ) : Array.Empty<RedImport>();
		} );

		var result = new List<Sound>();
		foreach ( var import in lines.SelectMany( l => l ) )
		{
			if ( import.Path.EndsWith( ".wem", StringComparison.Ordinal ) && mount.Archives.Contains( import.Path ) )
				result.Add( new Sound( ResourcePath.ToMountPath( import.Path ), new WemSoundLoader( import.Path ) ) );
		}

		return result;
	}
}
