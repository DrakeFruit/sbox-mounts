using System.Globalization;

namespace Cyberpunk2077;

// An attack's animation and when things happen in it, in seconds from its start: Strike is when the blow lands, Recover when
// the next attack may begin
internal readonly record struct MeleeMove( string Name, float Duration, float Strike, float Recover );

// The weapon's attacks are its clips: a combo of light attacks and a pair of heavy ones. A swing continues as the clip named for
// what it struck, which starts where the swing's own pose is at the moment of contact.
internal static class MeleeMoves
{
	public const int MaxAttacks = 9;

	// A combo of this many blows where the game's data doesn't say
	public const int DefaultAttacks = 3;

	// The blow lands this far through the clip's active phase; the game's follow-up clips start from there
	const float StrikeInActive = 0.3f;

	const float DefaultStrike = 0.3f;
	const float DefaultRecover = 0.6f;

	public static string Hit( string attack ) => $"{attack}_hit";

	public static string Deflect( string attack ) => $"{attack}_deflect";

	// Combo_attack_01 onward, the last step being final_attack_NN where the weapon has one
	public static IReadOnlyList<string> Combo( AnimSet arms, int attacks )
	{
		var combo = new List<string>();
		var steps = Math.Clamp( attacks, 1, MaxAttacks );
		for ( var step = 1; step <= steps; step++ )
		{
			var final = $"final_attack_{step:00}";
			var clip = step == steps && arms.Contains( final ) ? final : $"combo_attack_{step:00}";
			if ( arms.Contains( clip ) ) combo.Add( clip );
		}

		return combo;
	}

	public static IReadOnlyList<string> Heavy( AnimSet arms ) => new[] { "heavy_attack_01", "heavy_attack_02" }.Where( arms.Contains ).ToList();

	public static MeleeMove Read( AnimSet arms, string clip )
	{
		var duration = arms.Duration( clip );
		var strike = arms.Phase( clip, "active" ) is { } active ? active.Start + active.Length * StrikeInActive : DefaultStrike;
		var recover = arms.Phase( clip, "recover" )?.Start ?? DefaultRecover;
		return new MeleeMove( clip, duration, Math.Min( strike, duration ), Math.Min( recover, duration ) );
	}

	// Prefab properties are plain values, so the moves are kept as text: name, duration, strike and recover, ';' between moves
	public static string Format( IEnumerable<MeleeMove> moves ) => string.Join( ';', moves.Select( m =>
		string.Create( CultureInfo.InvariantCulture, $"{m.Name},{m.Duration},{m.Strike},{m.Recover}" ) ) );

	public static MeleeMove[] Parse( string text )
	{
		if ( string.IsNullOrEmpty( text ) ) return [];

		return text.Split( ';' ).Select( entry =>
		{
			var fields = entry.Split( ',' );
			float Field( int i ) => float.Parse( fields[i], CultureInfo.InvariantCulture );
			return new MeleeMove( fields[0], Field( 1 ), Field( 2 ), Field( 3 ) );
		} ).ToArray();
	}
}
