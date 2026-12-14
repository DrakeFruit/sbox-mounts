namespace Cyberpunk2077;

// Attacks, ComboDuration and Reach (meters) are a melee weapon's combo length, time between blows and how far it strikes; BlastDamage and
// BlastRadius (meters) a grenade's explosion
internal readonly record struct WeaponStats( float? CycleTime, int? MagazineCapacity, int? Pellets, float? Spread, float? Range, float? Dps,
	float? EquipDuration, float? ReloadDuration, float? EmptyReloadDuration, int? Attacks = null, float? ComboDuration = null, float? Reach = null, float? BlastDamage = null, float? BlastRadius = null );

// Damage and reload timing also depend on the game's RPG and animation systems, so they only follow the data where it states them
internal static class WeaponTweakStats
{
	static readonly ulong CycleTime = TweakDb.Id( "BaseStats.CycleTimeBase" );
	static readonly ulong MagazineCapacity = TweakDb.Id( "BaseStats.MagazineCapacityBase" );
	static readonly ulong Pellets = TweakDb.Id( "BaseStats.ProjectilesPerShotBase" );
	static readonly ulong Spread = TweakDb.Id( "BaseStats.SpreadDefaultX" );
	static readonly ulong Range = TweakDb.Id( "BaseStats.MaximumRange" );
	static readonly ulong Dps = TweakDb.Id( "BaseStats.DPS" );
	static readonly ulong EquipDuration = TweakDb.Id( "BaseStats.EquipDuration" );
	static readonly ulong ReloadTime = TweakDb.Id( "BaseStats.ReloadTimeBase" );
	static readonly ulong ReloadEndTime = TweakDb.Id( "BaseStats.ReloadEndTimeBase" );
	static readonly ulong EmptyReloadTime = TweakDb.Id( "BaseStats.EmptyReloadTime" );
	static readonly ulong EmptyReloadEndTime = TweakDb.Id( "BaseStats.EmptyReloadEndTime" );
	static readonly ulong Attacks = TweakDb.Id( "BaseStats.AttacksNumber" );
	static readonly ulong ComboDuration = TweakDb.Id( "BaseStats.MeleeAttackComboDuration" );
	static readonly ulong Reach = TweakDb.Id( "BaseStats.Range" );
	static readonly ulong PhysicalDamage = TweakDb.Id( "BaseStats.PhysicalDamage" );
	static readonly ulong ThermalDamage = TweakDb.Id( "BaseStats.ThermalDamage" );
	static readonly ulong ElectricDamage = TweakDb.Id( "BaseStats.ElectricDamage" );

	// A record's modifiers sit in its stat groups and its own list; the first valid value of each stat wins, and the
	// weapon's own preset comes before its base item. Some records list a DPS multiplier before the real figure, hence the floor.
	public static WeaponStats Read( TweakDb db, WeaponDefinition weapon )
	{
		float? cycleTime = null, spread = null, range = null, dps = null, equip = null, reload = null, reloadEnd = null, emptyReload = null, emptyReloadEnd = null;
		int? magazineCapacity = null, pellets = null, attacks = null;
		float? comboDuration = null, reach = null, blastDamage = null, blastRadius = null;

		foreach ( var modifier in weapon.TweakRecords.SelectMany( record => Modifiers( db, TweakDb.Id( record ) ) ) )
		{
			if ( !db.TryGetId( TweakDb.Append( modifier, ".statType" ), out var stat ) ||
				!db.TryGetFloat( TweakDb.Append( modifier, ".value" ), out var value ) || !float.IsFinite( value ) ) continue;

			if ( stat == CycleTime ) cycleTime ??= Positive( value );
			else if ( stat == MagazineCapacity ) magazineCapacity ??= Whole( value );
			else if ( stat == Pellets ) pellets ??= Whole( value );
			else if ( stat == Spread ) spread ??= Positive( value );
			else if ( stat == Range ) range ??= Positive( value );
			else if ( stat == Dps ) dps ??= value >= 5 ? value : null;
			else if ( stat == EquipDuration ) equip ??= Positive( value );
			else if ( stat == ReloadTime ) reload ??= Positive( value );
			else if ( stat == ReloadEndTime ) reloadEnd ??= Positive( value );
			else if ( stat == EmptyReloadTime ) emptyReload ??= Positive( value );
			else if ( stat == EmptyReloadEndTime ) emptyReloadEnd ??= Positive( value );
			else if ( stat == Attacks ) attacks ??= Whole( value );
			else if ( stat == ComboDuration ) comboDuration ??= Positive( value );
			else if ( stat == Reach )
			{
				reach ??= Positive( value );
				blastRadius = Math.Max( blastRadius ?? 0, value );
			}
			else if ( stat == PhysicalDamage || stat == ThermalDamage || stat == ElectricDamage ) blastDamage ??= value >= 5 ? value : null;
		}

		return new WeaponStats( cycleTime, magazineCapacity, pellets, spread, range, dps, equip,
			reload is null ? null : reload + (reloadEnd ?? 0), emptyReload is null ? null : emptyReload + (emptyReloadEnd ?? reloadEnd ?? 0), attacks, comboDuration, reach, blastDamage, blastRadius is > 0 ? blastRadius : null );
	}

	static IEnumerable<ulong> Modifiers( TweakDb db, ulong record )
	{
		if ( db.TryGetIds( TweakDb.Append( record, ".statModifierGroups" ), out var groups ) )
		{
			foreach ( var group in groups )
			{
				if ( db.TryGetIds( TweakDb.Append( group, ".statModifiers" ), out var grouped ) )
				{
					foreach ( var modifier in grouped ) yield return modifier;
				}
			}
		}

		if ( db.TryGetIds( TweakDb.Append( record, ".statModifiers" ), out var own ) )
		{
			foreach ( var modifier in own ) yield return modifier;
		}
	}

	static float? Positive( float value ) => value > 0 ? value : null;

	static int? Whole( float value ) => value >= 1 && value < short.MaxValue && value == MathF.Truncate( value ) ? (int)value : null;
}
