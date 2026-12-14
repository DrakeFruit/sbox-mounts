namespace Cyberpunk2077;

// Every weapon with a view model's arms animations and a TweakDB record. Titles are the in-game names, and the sound prefixes the
// weapons' Wwise event names. Automatic is whether a firearm's first trigger mode is full auto.
internal static class WeaponTable
{
	const string MeleeFolder = @"base\weapons\melee\";

	const string FistHit = "w_melee_fist_hit_body_normal";
	const string FistDeflect = "w_melee_fists_deflect";
	const string BladeHit = "w_melee_blade_slash";
	const string StabHit = "w_melee_blade_stab";
	const string MetalDeflect = "w_melee_blunt_impact_metal";

	static string Appearance( string path ) => $@"{MeleeFolder}{path}_appearances.app";

	static WeaponGrip Meshes( string rig, string clips, params string[] meshes ) => new( rig, meshes.Select( m => $@"{MeleeFolder}{m}.mesh" ).ToArray(), clips );

	static WeaponGrip Mesh( string mesh ) => Meshes( WeaponModelBuilder.GripRig, null, mesh );

	// A property rather than a field: hotloading keeps static fields' old values, so weapons added since wouldn't register
	public static IReadOnlyList<WeaponDefinition> All =>
	[
		new( "chao", "A-22B Chao", WeaponClass.Handgun, "handgun", "kangtao_chao", "Chao", "w_gun_pistol_smart_chao", true ),
		new( "kenshin", "JKE-X2 Kenshin", WeaponClass.Handgun, "handgun", "arasaka_kenshin", "Kenshin", "w_gun_pistol_tech_kenshin", false ),
		new( "lexington", "M-10AF Lexington", WeaponClass.Handgun, "handgun", "militech_lexington", "Lexington", "w_gun_pistol_power_lexington", true ),
		new( "liberty", "Liberty", WeaponClass.Handgun, "handgun", "constitutional_liberty", "Liberty", "w_gun_pistol_power_liberty", false, appearance: @"base\weapons\firearms\handgun\constitutional_liberty\appearances\w_handgun__constitutional_liberty__base1_01.app" ),
		new( "nue", "Nue", WeaponClass.Handgun, "handgun", "tsunami_nue", "Nue", "w_gun_pistol_power_nue", false ),
		new( "omaha", "M-76e Omaha", WeaponClass.Handgun, "handgun", "militech_omaha", "Omaha", "w_gun_pistol_tech_omaha", false ),
		new( "silverhand", "Johnny's Revolver", WeaponClass.Handgun, "handgun", "malorian_silverhand", "Silverhand", "w_gun_pistol_power_silverhand", false ),
		new( "slaughtomatic", "Slaught-O-Matic", WeaponClass.Handgun, "handgun", "budget_slaughtomatic", "Slaughtomatic", "w_gun_pistol_power_slaughtomatic", true ),
		new( "unity", "Unity", WeaponClass.Handgun, "handgun", "constitutional_unity", "Unity", "w_gun_pistol_power_unity", false ),
		new( "yukimura", "HJKE-11 Yukimura", WeaponClass.Handgun, "handgun", "arasaka_yukimura", "Yukimura", "w_gun_pistol_smart_yukimura", true ),
		new( "burya", "RT-46 Burya", WeaponClass.Revolver, "revolver", "techtronika_burya", "Burya", "w_gun_revol_tech_burya", false ),
		new( "nova", "DR5 Nova", WeaponClass.Revolver, "revolver", "darra_nova", "Nova", "w_gun_revol_power_nova", false ),
		new( "overture", "Overture", WeaponClass.Revolver, "revolver", "malorian_overture", "Overture", "w_gun_revol_power_overture", false ),
		new( "quasar", "DR-12 Quasar", WeaponClass.Revolver, "revolver", "darra_quasar", "Quasar", "w_gun_revol_tech_quasar", false ),
		new( "ajax", "M251s Ajax", WeaponClass.AssaultRifle, "rifle_assault", "militech_ajax", "Ajax", "w_gun_rifle_power_ajax", true ),
		new( "copperhead", "D5 Copperhead", WeaponClass.AssaultRifle, "rifle_assault", "nokota_copperhead", "Copperhead", "w_gun_rifle_power_copperhead", true ),
		new( "masamune", "HJSH-18 Masamune", WeaponClass.AssaultRifle, "rifle_assault", "arasaka_masamune", "Masamune", "w_gun_rifle_power_masamune", false ),
		new( "sidewinder", "D5 Sidewinder", WeaponClass.AssaultRifle, "rifle_assault", "nokota_sidewinder", "Sidewinder", "w_gun_smg_smart_sidewinder", true ),
		new( "achilles", "M-179e Achilles", WeaponClass.PrecisionRifle, "rifle_precision", "militech_achilles", "Achilles", "w_gun_rifle_tech_achilles", false ),
		new( "kolac", "Kolac", WeaponClass.PrecisionRifle, "rifle_precision", "rostovic_kolac", "Kolac", "w_gun_rifle_power_kolac", false ),
		new( "sor22", "SOR-22", WeaponClass.PrecisionRifle, "rifle_precision", "midnight_sor22", "Sor22", "w_gun_rifle_power_sor22", false ),
		new( "ashura", "Ashura", WeaponClass.SniperRifle, "rifle_sniper", "tsunami_ashura", "Ashura", "w_gun_sniper_smart_ashura", false ),
		new( "grad", "SPT32 Grad", WeaponClass.SniperRifle, "rifle_sniper", "techtronika_grad", "Grad", "w_gun_sniper_power_grad", false ),
		new( "nekomata", "Nekomata", WeaponClass.SniperRifle, "rifle_sniper", "tsunami_nekomata", "Nekomata", "w_gun_sniper_tech_nekomata", false ),
		new( "carnage", "Carnage", WeaponClass.Shotgun, "shotgun", "budget_carnage", "Carnage", "w_gun_shotgun_power_carnage", false ),
		new( "crusher", "Crusher", WeaponClass.Shotgun, "revolver", "militech_crusher", "Crusher", "w_gun_revol_power_crusher", true, holdType: WeaponHolds.Pistol ),
		new( "pozhar", "VST-37 Pozhar", WeaponClass.Shotgun, "rifle_precision", "techtronika_pozhar", "Pozhar", "w_gun_rifle_power_pozhar", true ),
		new( "tactician", "M2038 Tactician", WeaponClass.Shotgun, "shotgun", "constitutional_tactician", "Tactician", "w_gun_shotgun_power_tactician", false, armsClips: @"base\animations\weapon\firearms\shotgun\constitutional_tactician\pwa_w_shotgun__constitutional_arms_tactician.anims" ),
		new( "zhuo", "L-69 Zhuo", WeaponClass.Shotgun, "special", "kangtao_zhuo", "Zhuo", "w_gun_shotgun_smart_zhuo", false ),
		new( "igla", "DB-4 Igla", WeaponClass.DualShotgun, "shotgun_dual", "rostovic_igla", "Igla", "w_gun_shotgun_power_igla", false ),
		new( "palica", "DB-4 Palica", WeaponClass.DualShotgun, "shotgun_dual", "rostovic_palica", "Palica", "w_gun_shotgun_smart_palica", false ),
		new( "satara", "DB-2 Satara", WeaponClass.DualShotgun, "shotgun_dual", "rostovic_satara", "Satara", "w_gun_shotgun_tech_satara", false ),
		new( "testera", "DB-2 Testera", WeaponClass.DualShotgun, "shotgun_dual", "rostovic_testera", "Testera", "w_gun_shotgun_power_testera", false, appearance: @"base\weapons\firearms\shotgun_dual\rostovic_testera\appearances\w_shotgun_dual__rostovic_testera__base1_01.app" ),
		new( "dian", "G-58 Dian", WeaponClass.SubmachineGun, "special", "kangtao_dian", "Dian", "w_gun_smg_smart_dian", true, armsClips: @"base\animations\weapon\firearms\special\kangtao_dian\pwa_w_special_kangtao_dian.anims" ),
		new( "pulsar", "DS1 Pulsar", WeaponClass.SubmachineGun, "smg", "darra_pulsar", "Pulsar", "w_gun_smg_power_pulsar", true ),
		new( "saratoga", "M221 Saratoga", WeaponClass.SubmachineGun, "smg", "militech_saratoga", "Saratoga", "w_gun_smg_power_saratoga", true ),
		new( "senkoh", "Senkoh LX", WeaponClass.SubmachineGun, "smg", "senkoh_lx", "Senkoh", "w_gun_smg_tech_senkoh", false ),
		new( "shingen", "TKI-20 Shingen", WeaponClass.SubmachineGun, "smg", "arasaka_shingen", "Shingen", "w_gun_smg_smart_shingen", false ),
		new( "defender", "M2067 Defender", WeaponClass.LightMachineGun, "lmg", "constitutional_defender", "Defender", "w_gun_lmg_power_defender", true ),
		new( "hmg", "Mk.31 HMG", WeaponClass.HeavyMachineGun, "special", "militech_hmg", "HMG", "w_gun_hmg_militech", true ),

		// Left out: the Kukri and Caretaker's Spade, whose meshes name materials (a multilayer setup, a bare "metal") that nothing in the game's archives defines
		WeaponDefinition.Melee( "fists", "Fists", WeaponClass.Fists, "Fists", "w_melee_fist", FistHit, FistDeflect ),
		WeaponDefinition.Melee( "knuckles", "Knuckles", WeaponClass.Fists, "Knuckles", "w_melee_fist", FistHit, FistDeflect, Appearance( @"fists\knuckles\w_knuckles" ), "default" ),
		WeaponDefinition.Melee( "knife", "Knife", WeaponClass.Knife, "Knife", "w_melee_knife", StabHit, MetalDeflect, Mesh( @"knife\combat\entities\meshes\w_knife__combat__grip1_01" ) ),
		WeaponDefinition.Melee( "punknife", "Punknife", WeaponClass.Knife, "Punk_Knife", "w_melee_knife", StabHit, MetalDeflect, Appearance( @"knife\punk\w_knife_punk" ), "default" ),
		WeaponDefinition.Melee( "kaiken", "Kaiken", WeaponClass.Knife, "Tanto", "w_melee_knife", StabHit, MetalDeflect, Appearance( @"knife\tanto\w_tanto" ), "default" ),
		WeaponDefinition.Melee( "chefs_knife", "Chef's Knife", WeaponClass.Knife, "Chefs_Knife", "w_melee_knife", StabHit, MetalDeflect, Appearance( @"blade_long\chefs_knife\w_chefs_knife" ), "default" ),
		WeaponDefinition.Melee( "neurotoxin_knife", "Neurotoxin Knife", WeaponClass.Knife, "Neurotoxin_Knife", "w_melee_knife", StabHit, MetalDeflect, Mesh( @"knife\neurotoxin\entities\meshes\w_knife__combat__grip1_02" ) ),
		WeaponDefinition.Melee( "katana", "Katana", WeaponClass.Katana, "Katana", "w_melee_katana", "w_melee_katana_impact_flesh", "w_melee_katana_impact_basic", Appearance( @"katana\w_katana" ), "04_default" ),
		WeaponDefinition.Melee( "electric_baton", "Electric Baton", WeaponClass.Baton, "Baton", "w_melee_baton", "w_melee_baton_sparks_hit", "w_melee_baton_sparks_block",
			Meshes( MeleeFolder + @"baton\telescope_baton\rig\w_baton__telescope_baton__grip3.rig", @"base\animations\weapon\baton\w_baton__telescope_baton__grip1.anims",
				@"baton\telescope_baton\entities\meshes\w_baton__telescope_baton__grip3_01" ) ),
		WeaponDefinition.Melee( "crowbar", "Crowbar", WeaponClass.OneHandedBlunt, "Crowbar", "w_melee_blunt", "w_melee_blunt_impact_crowbar", MetalDeflect, Appearance( @"club_1h\crowbar\w_crowbar" ), "default" ),
		WeaponDefinition.Melee( "steel_pipe", "Steel Pipe", WeaponClass.OneHandedBlunt, "Iron_Pipe", "w_melee_blunt", "w_melee_blunt_impact_iron_pipe", MetalDeflect, Appearance( @"club_1h\iron_pipe\w_iron_pipe" ), "default" ),
		WeaponDefinition.Melee( "tire_iron", "Tire Iron", WeaponClass.OneHandedBlunt, "Tire_Iron", "w_melee_blunt", "w_melee_blunt_impact_metal", MetalDeflect, Appearance( @"club_1h\tire_iron\w_tire_iron" ), "default" ),
		WeaponDefinition.Melee( "machete", "Machete", WeaponClass.OneHandedBlunt, "Machete", "w_melee_blade", BladeHit, MetalDeflect, Appearance( @"blade_long\machete\w_machete" ), "default" ),
		WeaponDefinition.Melee( "razor", "Razor", WeaponClass.OneHandedBlunt, "Machete_Borg", "w_melee_borg_machete", "w_melee_borg_machete_imp_flesh", MetalDeflect, Appearance( @"blade_long\machete_borg\w_machete_borg" ), "default" ),
		WeaponDefinition.Melee( "tomahawk", "Tomahawk", WeaponClass.OneHandedBlunt, "Tomahawk", "w_melee_blade", BladeHit, MetalDeflect, Appearance( @"club_1h\tomahawk\w_tomahawk" ), "default" ),
		WeaponDefinition.Melee( "butchers_cleaver", "Butcher's Cleaver", WeaponClass.OneHandedBlunt, "Items.Preset_Butchers_Knife_Iconic", "w_melee_blade", BladeHit, MetalDeflect, Appearance( @"blade_long\butchers_knife\butchers_knife" ), "iconic" ),
		WeaponDefinition.Melee( "cut_o_matic", "Cut-o-Matic", WeaponClass.OneHandedBlunt, "Chainsword", "w_melee_cut_o_matic", "w_melee_cut_o_matic_hit", MetalDeflect, Appearance( @"blade_long\budget_chainsword\w_budget_chainsword" ), "default" ),
		WeaponDefinition.Melee( "sir_john_phallustiff", "Sir John Phallustiff", WeaponClass.OneHandedBlunt, "Items.Preset_Dildo_Stout", "w_melee_dildo", "w_melee_dildo_hit", MetalDeflect, Appearance( @"club_1h\dildo\w_dildo" ), "default" ),
		WeaponDefinition.Melee( "baseball_bat", "Baseball Bat", WeaponClass.TwoHandedBlunt, "Baseball_Bat", "w_melee_blunt", "w_melee_blunt_impact_bat", MetalDeflect, Appearance( @"club_2h\baseball_bat\w_baseball_bat" ), "basic_default" ),
		WeaponDefinition.Melee( "kanabo", "Kanabo", WeaponClass.TwoHandedBlunt, "Kanabo", "w_melee_blunt", "w_melee_blunt_impact_hammer", MetalDeflect, Appearance( @"sledge_hammer\kanabo\w_kanabo" ), "default" ),
		WeaponDefinition.Melee( "hammer", "Hammer", WeaponClass.Hammer, "Hammer", "w_melee_sledgehammer", "w_melee_sledgehammer_impact", MetalDeflect,
			Meshes( MeleeFolder + @"sledge_hammer\rig\w_sledge_hammer__grip1.rig", null, @"sledge_hammer\tech\entities\meshes\w_sledge_hammer__tech__grip1_01" ) ),
		// Grenades: only the frag grenade's explosion is stated as damage and a radius. The others' effects are status effects, which are
		// the game's own systems: flash, EMP, incendiary, biohazard, recon, cutting, sonic, smoke.
		WeaponDefinition.Throwable( "frag_grenade", "F-GX Frag Grenade", "Items.GrenadeFragRegular", @"base\animations\items\player\grenade\w_explosives_001__frag_grenade\pwa_w_explosives_001__frag_grenade.anims",
			new( @"base\weapons\explosives\w_explosives_001__frag_grenade\rig\w_explosives_001__frag_grenade.rig", [
				@"base\weapons\explosives\w_explosives_001__frag_grenade\entities\meshes\w_explosives_001__frag_grenade_01.mesh",
				@"base\weapons\explosives\w_explosives_001__frag_grenade\entities\meshes\w_explosives_001__frag_grenade_01_lug_01.mesh",
				@"base\weapons\explosives\w_explosives_001__frag_grenade\entities\meshes\w_explosives_001__frag_grenade_01_safe_pin_01.mesh"] ) ),
	];
}
