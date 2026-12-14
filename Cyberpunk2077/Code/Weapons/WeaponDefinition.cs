namespace Cyberpunk2077;

internal enum WeaponKind { Firearm, Melee, Throwable }

internal enum WeaponClass
{
	Handgun, Revolver, AssaultRifle, PrecisionRifle, SniperRifle, Shotgun, DualShotgun, SubmachineGun, LightMachineGun, HeavyMachineGun,
	Fists, Knife, Katana, Baton, OneHandedBlunt, TwoHandedBlunt, Hammer,
	Grenade,
}

// What a class shares where the game's data for a weapon doesn't say: Dps stands in for a record without one. Spreads are
// degrees. A Pellets class fires a volley of its weapon's ProjectilesPerShot, spread as the record states. ArmsClips is the
// class's clip set where the weapons' own sit in no folder of their own.
internal readonly record struct WeaponClassInfo( WeaponKind Kind, string HoldType, float Dps, float Spread = 0, float SpreadGrowth = 0, bool Pellets = false, string ArmsClips = null );

// The meshes, rig and clips of a melee weapon with no appearance file of its own, or one the game's tables point at only by
// the name of an appearance in a shared file. A grip's mesh is skinned to the rig's "base" bone.
internal sealed record WeaponGrip( string Rig, string[] Meshes, string Clips = null );

internal sealed record WeaponAssets( string Appearance, string ArmsClips, string AppearanceName = null, WeaponGrip Grip = null );

// Folder and Model name a firearm's directories under the game's weapons and weapon animations; the paths derived from them
// can be overridden for the few that break the convention. Item names its TweakDB records (Items.Preset_<Item>_Default, else Items.Base_<Item>),
// or is the record itself when it has a dot.
// Melee weapons name the events their blows sound with.
internal sealed record WeaponDefinition( string Id, string Title, WeaponClass Class, string Item, string SoundPrefix, WeaponAssets Assets,
	bool Automatic = false, string HoldType = null, string HitSound = null, string DeflectSound = null )
{
	const string MeleeAnimations = @"base\animations\weapon\";

	public WeaponDefinition( string id, string title, WeaponClass @class, string folder, string model, string item, string soundPrefix, bool automatic,
		string holdType = null, string appearance = null, string armsClips = null )
		: this( id, title, @class, item, soundPrefix, new WeaponAssets( appearance ?? $@"base\weapons\firearms\{folder}\{model}\w_{folder}__{model}.app",
			armsClips ?? $@"base\animations\weapon\firearms\{folder}\{model}\pwa_w_{folder}__{model}.anims" ), automatic, holdType )
	{
	}

	// Taking its model from an appearance (of a file with several) in the game's weapon folders
	public static WeaponDefinition Melee( string id, string title, WeaponClass @class, string item, string soundPrefix, string hit, string deflect, string appearance, string appearanceName )
		=> new( id, title, @class, item, soundPrefix, new WeaponAssets( appearance, Info( @class ).ArmsClips, appearanceName ), HitSound: hit, DeflectSound: deflect );

	// Taking its model from meshes and a rig directly. Fists have neither, and come out of the arms alone.
	public static WeaponDefinition Melee( string id, string title, WeaponClass @class, string item, string soundPrefix, string hit, string deflect, WeaponGrip grip = null )
		=> new( id, title, @class, item, soundPrefix, new WeaponAssets( null, Info( @class ).ArmsClips, Grip: grip ), HitSound: hit, DeflectSound: deflect );

	// A grenade comes from meshes and a rig, and has clips of its own
	public static WeaponDefinition Throwable( string id, string title, string item, string clips, WeaponGrip grip )
		=> new( id, title, WeaponClass.Grenade, item, "grenade", new WeaponAssets( null, clips, Grip: grip ) );

	static WeaponClassInfo Info( WeaponClass @class ) => @class switch
	{
		WeaponClass.Handgun => FirearmClass( WeaponHolds.Pistol, 56, 0.2f, 1.5f ),
		WeaponClass.Revolver => FirearmClass( WeaponHolds.Pistol, 43, 0.2f, 1.5f ),
		WeaponClass.AssaultRifle => FirearmClass( WeaponHolds.Rifle, 50, 0.2f, 1.5f ),
		WeaponClass.PrecisionRifle => FirearmClass( WeaponHolds.Rifle, 43, 0.1f, 1 ),
		WeaponClass.SniperRifle => FirearmClass( WeaponHolds.Rifle, 35, 0.05f, 0.6f ),
		WeaponClass.Shotgun => FirearmClass( WeaponHolds.Shotgun, 80, 3, 0.5f, pellets: true ),
		WeaponClass.DualShotgun => FirearmClass( WeaponHolds.Shotgun, 90, 3, 0.5f, pellets: true ),
		WeaponClass.SubmachineGun => FirearmClass( WeaponHolds.Smg, 66, 0.3f, 1.5f ),
		WeaponClass.LightMachineGun => FirearmClass( WeaponHolds.Rifle, 65, 0.3f, 1.5f ),
		WeaponClass.HeavyMachineGun => FirearmClass( WeaponHolds.Rifle, 133, 0.4f, 1.5f ),
		WeaponClass.Fists => MeleeClass( WeaponHolds.Fists, 50, "melee_fists", "pwa_fists" ),
		WeaponClass.Knife => MeleeClass( WeaponHolds.Knife, 76, "knife", "pwa_knife" ),
		WeaponClass.Katana => MeleeClass( WeaponHolds.Melee, 73, "katana", "pwa_katana" ),
		WeaponClass.Baton => MeleeClass( WeaponHolds.Melee, 67, "baton", "pwa_baton" ),
		WeaponClass.OneHandedBlunt => MeleeClass( WeaponHolds.Melee, 67, "one_handed_blunt", "pwa_one_handed_blunt" ),
		WeaponClass.TwoHandedBlunt => MeleeClass( WeaponHolds.MeleeTwoHanded, 67, "two_handed_blunt", "pwa_two_handed_blunt" ),
		WeaponClass.Grenade => new( WeaponKind.Throwable, WeaponHolds.Throwable, 0 ),
		_ => MeleeClass( WeaponHolds.MeleeTwoHanded, 67, "two_handed_hammer", "pwa_two_handed_hammer" ),
	};

	static WeaponClassInfo FirearmClass( string hold, float dps, float spread, float growth, bool pellets = false ) => new( WeaponKind.Firearm, hold, dps, spread, growth, pellets );

	static WeaponClassInfo MeleeClass( string hold, float dps, string folder, string clips ) => new( WeaponKind.Melee, hold, dps, ArmsClips: $@"{MeleeAnimations}{folder}\{clips}.anims" );

	public WeaponClassInfo ClassInfo => Info( Class );

	public WeaponKind Kind => ClassInfo.Kind;

	public string ViewModelPath => $"weapons/{Id}/view";
	public string WorldModelPath => $"weapons/{Id}/world";
	public string PrefabPath => $"weapons/{Id}";

	public IEnumerable<string> TweakRecords => Item.Contains( '.' ) ? [Item] : [$"Items.Preset_{Item}_Default", $"Items.Base_{Item}"];

	public string Sound( string action ) => $"{SoundPrefix}_{action}";

	public static string MountPath( string path, string extension ) => $"mount://{GameMount.MountIdent}/{path}.{extension}";
}
