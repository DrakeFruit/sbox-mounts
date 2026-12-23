namespace Unity.Bonelab;

/// <summary>Serialized definition for one BONELAB firearm, baked from its original prefab data.</summary>
public sealed class BonelabFirearmDef
{
	public string Key { get; init; }
	public string Title { get; init; }
	public string ModelPath { get; init; }
	public string IconPath { get; init; }
	public string Category { get; init; }
	public string HoldType { get; init; }
	public string AmmoPath { get; init; }
	public string[] FireSounds { get; init; }
	public string[] DrySounds { get; init; }
	public string[] GrabSounds { get; init; }
	public string[] MagOutSounds { get; init; }
	public string[] MagInSounds { get; init; }
	public string[] SlideSounds { get; init; }
	public int ClipSize { get; init; }
	public int StartingAmmo { get; init; }
	public int Pellets { get; init; }
	public int Value { get; init; }
	public int PreferredSlot { get; init; }
	public int SlotOrder { get; init; }
	public float Rpm { get; init; }
	public float ReloadTime { get; init; }
	public float DeployTime { get; init; } = 0.2f;
	public float Damage { get; init; }
	public float Range { get; init; }
	public float Force { get; init; }
	public float SpreadBaseX { get; init; }
	public float SpreadBaseY { get; init; }
	public float SpreadGrowthX { get; init; }
	public float SpreadGrowthY { get; init; }
	public float SpreadRecovery { get; init; }
	public bool Automatic { get; init; }
	public bool Silenced { get; init; }
}

/// <summary>Every BONELAB firearm except the hand-tuned 1911, which lives in Bonelab1911.cs.</summary>
public static class BonelabFirearmCatalog
{
	public static readonly BonelabFirearmDef[] All =
	[
		new() {
			Key = "m9", Title = "M9", ModelPath = "models/handgun_M9", IconPath = "textures/weapon_1911_icon",
			Category = "pistol", HoldType = "pistol_two_handed", AmmoPath = "ammo/9mm.ammo",
			FireSounds = ["M9_gunshot1", "M9_gunshot2", "M9_gunshot3"], DrySounds = ["1911_clicks1", "1911_clicks2", "1911_clicks3"], GrabSounds = ["1911_grab"],
			MagOutSounds = ["1911_magazine_remove"], MagInSounds = ["1911_magazine_insert"], SlideSounds = ["1911_slide_release"],
			ClipSize = 15, StartingAmmo = 60, Pellets = 1, Value = 2, PreferredSlot = 1, SlotOrder = 0,
			Rpm = 1200f, ReloadTime = 1.4f, Damage = 20f, Range = 6000f, Force = 350f,
			SpreadBaseX = 0.4f, SpreadBaseY = 0.25f, SpreadGrowthX = 2.5f, SpreadGrowthY = 2.5f, SpreadRecovery = 0.22f,
			Automatic = false, Silenced = false,
		},
		new() {
			Key = "p350", Title = "P350", ModelPath = "models/handgun_P350", IconPath = "textures/weapon_1911_icon",
			Category = "pistol", HoldType = "pistol_two_handed", AmmoPath = "ammo/9mm.ammo",
			FireSounds = ["1911_gunshot1", "1911_gunshot2", "1911_gunshot3"], DrySounds = ["1911_clicks1", "1911_clicks2", "1911_clicks3"], GrabSounds = ["1911_grab"],
			MagOutSounds = ["1911_magazine_remove"], MagInSounds = ["1911_magazine_insert"], SlideSounds = ["1911_slide_release"],
			ClipSize = 12, StartingAmmo = 48, Pellets = 1, Value = 2, PreferredSlot = 1, SlotOrder = 1,
			Rpm = 1200f, ReloadTime = 1.4f, Damage = 22f, Range = 6000f, Force = 350f,
			SpreadBaseX = 0.4f, SpreadBaseY = 0.25f, SpreadGrowthX = 2.5f, SpreadGrowthY = 2.5f, SpreadRecovery = 0.22f,
			Automatic = false, Silenced = false,
		},
		new() {
			Key = "pt8alaris", Title = "PT-8 Alaris", ModelPath = "models/handgun_PT8_Alaris", IconPath = "textures/weapon_1911_icon",
			Category = "pistol", HoldType = "pistol_two_handed", AmmoPath = "ammo/9mm.ammo",
			FireSounds = ["SilencerGunShots1 SS012601"], DrySounds = ["1911_clicks1", "1911_clicks2", "1911_clicks3"], GrabSounds = ["1911_grab"],
			MagOutSounds = ["1911_magazine_remove"], MagInSounds = ["1911_magazine_insert"], SlideSounds = ["1911_slide_release"],
			ClipSize = 15, StartingAmmo = 60, Pellets = 1, Value = 2, PreferredSlot = 1, SlotOrder = 2,
			Rpm = 1200f, ReloadTime = 1.4f, Damage = 22f, Range = 6000f, Force = 350f,
			SpreadBaseX = 0.35f, SpreadBaseY = 0.2f, SpreadGrowthX = 2.2f, SpreadGrowthY = 2.2f, SpreadRecovery = 0.22f,
			Automatic = false, Silenced = true,
		},
		new() {
			Key = "eder22", Title = "Eder22", ModelPath = "models/handgun_Eder22", IconPath = "textures/weapon_1911_icon",
			Category = "pistol", HoldType = "pistol_two_handed", AmmoPath = "ammo/9mm.ammo",
			FireSounds = ["light_pistol_gunshot1", "light_pistol_gunshot2", "light_pistol_gunshot3"], DrySounds = ["1911_clicks1", "1911_clicks2", "1911_clicks3"], GrabSounds = ["1911_grab"],
			MagOutSounds = ["1911_magazine_remove"], MagInSounds = ["1911_magazine_insert"], SlideSounds = ["1911_slide_release"],
			ClipSize = 15, StartingAmmo = 60, Pellets = 1, Value = 2, PreferredSlot = 1, SlotOrder = 3,
			Rpm = 1200f, ReloadTime = 1.3f, Damage = 16f, Range = 6000f, Force = 300f,
			SpreadBaseX = 0.3f, SpreadBaseY = 0.2f, SpreadGrowthX = 2.0f, SpreadGrowthY = 2.0f, SpreadRecovery = 0.22f,
			Automatic = false, Silenced = false,
		},
		new() {
			Key = "eder22training", Title = "Eder22 Training", ModelPath = "models/handgun_Eder22_training", IconPath = "textures/weapon_1911_icon",
			Category = "pistol", HoldType = "pistol_two_handed", AmmoPath = "ammo/9mm.ammo",
			FireSounds = ["light_pistol_gunshot1", "light_pistol_gunshot2", "light_pistol_gunshot3"], DrySounds = ["1911_clicks1", "1911_clicks2", "1911_clicks3"], GrabSounds = ["1911_grab"],
			MagOutSounds = ["1911_magazine_remove"], MagInSounds = ["1911_magazine_insert"], SlideSounds = ["1911_slide_release"],
			ClipSize = 15, StartingAmmo = 60, Pellets = 1, Value = 2, PreferredSlot = 1, SlotOrder = 4,
			Rpm = 900f, ReloadTime = 1.3f, Damage = 12f, Range = 5000f, Force = 250f,
			SpreadBaseX = 0.3f, SpreadBaseY = 0.2f, SpreadGrowthX = 2.0f, SpreadGrowthY = 2.0f, SpreadRecovery = 0.22f,
			Automatic = false, Silenced = false,
		},
		new() {
			Key = "gruber", Title = "Gruber", ModelPath = "models/handgun_Gruber", IconPath = "textures/weapon_1911_icon",
			Category = "pistol", HoldType = "pistol_two_handed", AmmoPath = "ammo/9mm.ammo",
			FireSounds = ["Gruber_gunshot1", "Gruber_gunshot2", "Gruber_gunshot3"], DrySounds = ["1911_clicks1", "1911_clicks2", "1911_clicks3"], GrabSounds = ["1911_grab"],
			MagOutSounds = ["1911_magazine_remove"], MagInSounds = ["1911_magazine_insert"], SlideSounds = ["1911_slide_release"],
			ClipSize = 20, StartingAmmo = 80, Pellets = 1, Value = 2, PreferredSlot = 1, SlotOrder = 5,
			Rpm = 800f, ReloadTime = 1.5f, Damage = 16f, Range = 6000f, Force = 300f,
			SpreadBaseX = 0.3f, SpreadBaseY = 0.2f, SpreadGrowthX = 2.0f, SpreadGrowthY = 2.0f, SpreadRecovery = 0.22f,
			Automatic = false, Silenced = false,
		},
		new() {
			Key = "mp5", Title = "MP5", ModelPath = "models/smg_MP5", IconPath = "textures/weapon_smg_icon",
			Category = "smg", HoldType = "smg", AmmoPath = "ammo/9mm.ammo",
			FireSounds = ["mp5_gunshot1", "mp5_gunshot2", "mp5_gunshot3"], DrySounds = ["m16_click1"], GrabSounds = ["m16_grab"],
			MagOutSounds = ["mp5_magazine_release"], MagInSounds = ["mp5_magazine_insert"], SlideSounds = ["mp5_handle_release"],
			ClipSize = 30, StartingAmmo = 120, Pellets = 1, Value = 3, PreferredSlot = 2, SlotOrder = 0,
			Rpm = 800f, ReloadTime = 1.8f, Damage = 18f, Range = 6000f, Force = 350f,
			SpreadBaseX = 0.5f, SpreadBaseY = 0.3f, SpreadGrowthX = 3.0f, SpreadGrowthY = 3.0f, SpreadRecovery = 0.25f,
			Automatic = true, Silenced = false,
		},
		new() {
			Key = "mp5kflashlight", Title = "MP5K (Flashlight)", ModelPath = "models/smg_MP5K_flashlight", IconPath = "textures/weapon_smg_icon",
			Category = "smg", HoldType = "smg", AmmoPath = "ammo/9mm.ammo",
			FireSounds = ["mp5_gunshot1", "mp5_gunshot2", "mp5_gunshot3"], DrySounds = ["m16_click1"], GrabSounds = ["m16_grab"],
			MagOutSounds = ["mp5_magazine_release"], MagInSounds = ["mp5_magazine_insert"], SlideSounds = ["mp5_handle_release"],
			ClipSize = 30, StartingAmmo = 120, Pellets = 1, Value = 3, PreferredSlot = 2, SlotOrder = 1,
			Rpm = 800f, ReloadTime = 1.8f, Damage = 18f, Range = 6000f, Force = 350f,
			SpreadBaseX = 0.5f, SpreadBaseY = 0.3f, SpreadGrowthX = 3.0f, SpreadGrowthY = 3.0f, SpreadRecovery = 0.25f,
			Automatic = true, Silenced = false,
		},
		new() {
			Key = "mp5kholosight", Title = "MP5K (Holosight)", ModelPath = "models/smg_MP5K_RDS", IconPath = "textures/weapon_smg_icon",
			Category = "smg", HoldType = "smg", AmmoPath = "ammo/9mm.ammo",
			FireSounds = ["mp5_gunshot1", "mp5_gunshot2", "mp5_gunshot3"], DrySounds = ["m16_click1"], GrabSounds = ["m16_grab"],
			MagOutSounds = ["mp5_magazine_release"], MagInSounds = ["mp5_magazine_insert"], SlideSounds = ["mp5_handle_release"],
			ClipSize = 30, StartingAmmo = 120, Pellets = 1, Value = 3, PreferredSlot = 2, SlotOrder = 2,
			Rpm = 800f, ReloadTime = 1.8f, Damage = 18f, Range = 6000f, Force = 350f,
			SpreadBaseX = 0.5f, SpreadBaseY = 0.3f, SpreadGrowthX = 3.0f, SpreadGrowthY = 3.0f, SpreadRecovery = 0.25f,
			Automatic = true, Silenced = false,
		},
		new() {
			Key = "mp5kironsights", Title = "MP5K", ModelPath = "models/smg_MP5K", IconPath = "textures/weapon_smg_icon",
			Category = "smg", HoldType = "smg", AmmoPath = "ammo/9mm.ammo",
			FireSounds = ["mp5_gunshot1", "mp5_gunshot2", "mp5_gunshot3"], DrySounds = ["m16_click1"], GrabSounds = ["m16_grab"],
			MagOutSounds = ["mp5_magazine_release"], MagInSounds = ["mp5_magazine_insert"], SlideSounds = ["mp5_handle_release"],
			ClipSize = 30, StartingAmmo = 120, Pellets = 1, Value = 3, PreferredSlot = 2, SlotOrder = 3,
			Rpm = 800f, ReloadTime = 1.8f, Damage = 18f, Range = 6000f, Force = 350f,
			SpreadBaseX = 0.5f, SpreadBaseY = 0.3f, SpreadGrowthX = 3.0f, SpreadGrowthY = 3.0f, SpreadRecovery = 0.25f,
			Automatic = true, Silenced = false,
		},
		new() {
			Key = "mp5klaser", Title = "MP5K (Laser)", ModelPath = "models/smg_MP5K_lasersight", IconPath = "textures/weapon_smg_icon",
			Category = "smg", HoldType = "smg", AmmoPath = "ammo/9mm.ammo",
			FireSounds = ["mp5_gunshot1", "mp5_gunshot2", "mp5_gunshot3"], DrySounds = ["m16_click1"], GrabSounds = ["m16_grab"],
			MagOutSounds = ["mp5_magazine_release"], MagInSounds = ["mp5_magazine_insert"], SlideSounds = ["mp5_handle_release"],
			ClipSize = 30, StartingAmmo = 120, Pellets = 1, Value = 3, PreferredSlot = 2, SlotOrder = 4,
			Rpm = 800f, ReloadTime = 1.8f, Damage = 18f, Range = 6000f, Force = 350f,
			SpreadBaseX = 0.45f, SpreadBaseY = 0.28f, SpreadGrowthX = 2.8f, SpreadGrowthY = 2.8f, SpreadRecovery = 0.25f,
			Automatic = true, Silenced = false,
		},
		new() {
			Key = "mp5ksabrelake", Title = "MP5K (Sabrelake)", ModelPath = "models/smg_MP5K_sabrelake", IconPath = "textures/weapon_smg_icon",
			Category = "smg", HoldType = "smg", AmmoPath = "ammo/9mm.ammo",
			FireSounds = ["mp5_gunshot1", "mp5_gunshot2", "mp5_gunshot3"], DrySounds = ["m16_click1"], GrabSounds = ["m16_grab"],
			MagOutSounds = ["mp5_magazine_release"], MagInSounds = ["mp5_magazine_insert"], SlideSounds = ["mp5_handle_release"],
			ClipSize = 30, StartingAmmo = 120, Pellets = 1, Value = 3, PreferredSlot = 2, SlotOrder = 5,
			Rpm = 900f, ReloadTime = 1.8f, Damage = 18f, Range = 6000f, Force = 350f,
			SpreadBaseX = 0.45f, SpreadBaseY = 0.28f, SpreadGrowthX = 2.8f, SpreadGrowthY = 2.8f, SpreadRecovery = 0.25f,
			Automatic = true, Silenced = false,
		},
		new() {
			Key = "ump", Title = "UMP", ModelPath = "models/smg_UMP", IconPath = "textures/weapon_smg_icon",
			Category = "smg", HoldType = "smg", AmmoPath = "ammo/9mm.ammo",
			FireSounds = ["UMP-45_gunshot1", "UMP-45_gunshot2", "UMP-45_gunshot3"], DrySounds = ["m16_click1"], GrabSounds = ["m16_grab"],
			MagOutSounds = ["mp5_magazine_release"], MagInSounds = ["mp5_magazine_insert"], SlideSounds = ["mp5_handle_release"],
			ClipSize = 30, StartingAmmo = 120, Pellets = 1, Value = 3, PreferredSlot = 2, SlotOrder = 6,
			Rpm = 600f, ReloadTime = 1.8f, Damage = 24f, Range = 6500f, Force = 380f,
			SpreadBaseX = 0.5f, SpreadBaseY = 0.3f, SpreadGrowthX = 3.0f, SpreadGrowthY = 3.0f, SpreadRecovery = 0.25f,
			Automatic = true, Silenced = false,
		},
		new() {
			Key = "uzi", Title = "Uzi", ModelPath = "models/smg_UZI", IconPath = "textures/weapon_smg_icon",
			Category = "smg", HoldType = "smg", AmmoPath = "ammo/9mm.ammo",
			FireSounds = ["uzi_gunshot1", "uzi_gunshot2", "uzi_gunshot3"], DrySounds = ["m16_click1"], GrabSounds = ["m16_grab"],
			MagOutSounds = ["1911_magazine_remove"], MagInSounds = ["1911_magazine_insert"], SlideSounds = ["1911_slide_release"],
			ClipSize = 30, StartingAmmo = 120, Pellets = 1, Value = 3, PreferredSlot = 2, SlotOrder = 7,
			Rpm = 600f, ReloadTime = 1.8f, Damage = 16f, Range = 6000f, Force = 320f,
			SpreadBaseX = 0.55f, SpreadBaseY = 0.35f, SpreadGrowthX = 3.4f, SpreadGrowthY = 3.4f, SpreadRecovery = 0.25f,
			Automatic = true, Silenced = false,
		},
		new() {
			Key = "vector", Title = "Vector", ModelPath = "models/smg_vector", IconPath = "textures/weapon_smg_icon",
			Category = "smg", HoldType = "smg", AmmoPath = "ammo/9mm.ammo",
			FireSounds = ["Pistol Silencer 01"], DrySounds = ["m16_click1"], GrabSounds = ["m16_grab"],
			MagOutSounds = ["mp5_magazine_release"], MagInSounds = ["mp5_magazine_insert"], SlideSounds = ["mp5_handle_release"],
			ClipSize = 25, StartingAmmo = 100, Pellets = 1, Value = 3, PreferredSlot = 2, SlotOrder = 8,
			Rpm = 1200f, ReloadTime = 1.8f, Damage = 18f, Range = 6000f, Force = 350f,
			SpreadBaseX = 0.45f, SpreadBaseY = 0.28f, SpreadGrowthX = 2.8f, SpreadGrowthY = 2.8f, SpreadRecovery = 0.25f,
			Automatic = true, Silenced = true,
		},
		new() {
			Key = "pdrc", Title = "PDR-C", ModelPath = "models/rifle_PDRC", IconPath = "textures/weapon_rifle_icon",
			Category = "rifle", HoldType = "rifle", AmmoPath = "ammo/rifle.ammo",
			FireSounds = ["PDR-C_gunshot1", "PDR-C_gunshot2", "PDR-C_gunshot3"], DrySounds = ["m16_click1"], GrabSounds = ["m16_grab"],
			MagOutSounds = ["m16_magazine_remove"], MagInSounds = ["m16_magazine_insert"], SlideSounds = ["mp5_handle_release"],
			ClipSize = 20, StartingAmmo = 80, Pellets = 1, Value = 3, PreferredSlot = 2, SlotOrder = 9,
			Rpm = 850f, ReloadTime = 1.9f, Damage = 26f, Range = 8000f, Force = 420f,
			SpreadBaseX = 0.5f, SpreadBaseY = 0.3f, SpreadGrowthX = 3.2f, SpreadGrowthY = 3.2f, SpreadRecovery = 0.26f,
			Automatic = true, Silenced = false,
		},
		new() {
			Key = "akm", Title = "AKM", ModelPath = "models/rifle_AKM", IconPath = "textures/weapon_rifle_icon",
			Category = "rifle", HoldType = "rifle", AmmoPath = "ammo/rifle.ammo",
			FireSounds = ["AKM_gunshot1", "AKM_gunshot2", "AKM_gunshot3"], DrySounds = ["m16_click1"], GrabSounds = ["m16_grab"],
			MagOutSounds = ["mp5_magazine_release"], MagInSounds = ["mp5_magazine_insert"], SlideSounds = ["m16_handle_release"],
			ClipSize = 30, StartingAmmo = 120, Pellets = 1, Value = 3, PreferredSlot = 2, SlotOrder = 10,
			Rpm = 600f, ReloadTime = 2.0f, Damage = 34f, Range = 8000f, Force = 500f,
			SpreadBaseX = 0.65f, SpreadBaseY = 0.4f, SpreadGrowthX = 4.0f, SpreadGrowthY = 4.0f, SpreadRecovery = 0.28f,
			Automatic = true, Silenced = false,
		},
		new() {
			Key = "m16acog", Title = "M16 (ACOG)", ModelPath = "models/rifle_M16_Scoped", IconPath = "textures/weapon_rifle_icon",
			Category = "rifle", HoldType = "rifle", AmmoPath = "ammo/rifle.ammo",
			FireSounds = ["m16_gunshot1", "m16_gunshot2", "m16_gunshot3"], DrySounds = ["m16_click1"], GrabSounds = ["m16_grab"],
			MagOutSounds = ["m16_magazine_remove"], MagInSounds = ["m16_magazine_insert"], SlideSounds = ["m16_handle_release"],
			ClipSize = 30, StartingAmmo = 120, Pellets = 1, Value = 3, PreferredSlot = 2, SlotOrder = 11,
			Rpm = 700f, ReloadTime = 2.0f, Damage = 30f, Range = 8000f, Force = 450f,
			SpreadBaseX = 0.5f, SpreadBaseY = 0.3f, SpreadGrowthX = 3.2f, SpreadGrowthY = 3.2f, SpreadRecovery = 0.26f,
			Automatic = false, Silenced = false,
		},
		new() {
			Key = "m16holosight", Title = "M16 (Holosight)", ModelPath = "models/rifle_M16_Holosight", IconPath = "textures/weapon_rifle_icon",
			Category = "rifle", HoldType = "rifle", AmmoPath = "ammo/rifle.ammo",
			FireSounds = ["m16_gunshot1", "m16_gunshot2", "m16_gunshot3"], DrySounds = ["m16_click1"], GrabSounds = ["m16_grab"],
			MagOutSounds = ["m16_magazine_remove"], MagInSounds = ["m16_magazine_insert"], SlideSounds = ["m16_handle_release"],
			ClipSize = 30, StartingAmmo = 120, Pellets = 1, Value = 3, PreferredSlot = 2, SlotOrder = 12,
			Rpm = 700f, ReloadTime = 2.0f, Damage = 30f, Range = 8000f, Force = 450f,
			SpreadBaseX = 0.5f, SpreadBaseY = 0.3f, SpreadGrowthX = 3.2f, SpreadGrowthY = 3.2f, SpreadRecovery = 0.26f,
			Automatic = false, Silenced = false,
		},
		new() {
			Key = "m16ironsights", Title = "M16 (Ironsights)", ModelPath = "models/rifle_M16_Ironsights", IconPath = "textures/weapon_rifle_icon",
			Category = "rifle", HoldType = "rifle", AmmoPath = "ammo/rifle.ammo",
			FireSounds = ["m16_gunshot1", "m16_gunshot2", "m16_gunshot3"], DrySounds = ["m16_click1"], GrabSounds = ["m16_grab"],
			MagOutSounds = ["m16_magazine_remove"], MagInSounds = ["m16_magazine_insert"], SlideSounds = ["m16_handle_release"],
			ClipSize = 30, StartingAmmo = 120, Pellets = 1, Value = 3, PreferredSlot = 2, SlotOrder = 13,
			Rpm = 700f, ReloadTime = 2.0f, Damage = 30f, Range = 8000f, Force = 450f,
			SpreadBaseX = 0.5f, SpreadBaseY = 0.3f, SpreadGrowthX = 3.2f, SpreadGrowthY = 3.2f, SpreadRecovery = 0.26f,
			Automatic = false, Silenced = false,
		},
		new() {
			Key = "m16laserforegrip", Title = "M16 (Laser Foregrip)", ModelPath = "models/rifle_M16_LaserForegrip", IconPath = "textures/weapon_rifle_icon",
			Category = "rifle", HoldType = "rifle", AmmoPath = "ammo/rifle.ammo",
			FireSounds = ["m16_gunshot1", "m16_gunshot2", "m16_gunshot3"], DrySounds = ["m16_click1"], GrabSounds = ["m16_grab"],
			MagOutSounds = ["m16_magazine_remove"], MagInSounds = ["m16_magazine_insert"], SlideSounds = ["m16_handle_release"],
			ClipSize = 30, StartingAmmo = 120, Pellets = 1, Value = 3, PreferredSlot = 2, SlotOrder = 14,
			Rpm = 700f, ReloadTime = 2.0f, Damage = 30f, Range = 8000f, Force = 450f,
			SpreadBaseX = 0.45f, SpreadBaseY = 0.28f, SpreadGrowthX = 3.0f, SpreadGrowthY = 3.0f, SpreadRecovery = 0.26f,
			Automatic = false, Silenced = false,
		},
		new() {
			Key = "mk18naked", Title = "MK18", ModelPath = "models/rifle_MK18", IconPath = "textures/weapon_rifle_icon",
			Category = "rifle", HoldType = "rifle", AmmoPath = "ammo/rifle.ammo",
			FireSounds = ["mk18_gunshot1", "mk18_gunshot2", "mk18_gunshot3"], DrySounds = ["m16_click1"], GrabSounds = ["m16_grab"],
			MagOutSounds = ["m16_magazine_remove"], MagInSounds = ["m16_magazine_insert"], SlideSounds = ["m16_handle_release"],
			ClipSize = 30, StartingAmmo = 120, Pellets = 1, Value = 3, PreferredSlot = 2, SlotOrder = 15,
			Rpm = 800f, ReloadTime = 2.0f, Damage = 28f, Range = 8000f, Force = 450f,
			SpreadBaseX = 0.5f, SpreadBaseY = 0.3f, SpreadGrowthX = 3.3f, SpreadGrowthY = 3.3f, SpreadRecovery = 0.26f,
			Automatic = true, Silenced = false,
		},
		new() {
			Key = "mk18holoforegrip", Title = "MK18 (Holo Foregrip)", ModelPath = "models/rifle_MK18_HoloForegrip", IconPath = "textures/weapon_rifle_icon",
			Category = "rifle", HoldType = "rifle", AmmoPath = "ammo/rifle.ammo",
			FireSounds = ["mk18_gunshot1", "mk18_gunshot2", "mk18_gunshot3"], DrySounds = ["m16_click1"], GrabSounds = ["m16_grab"],
			MagOutSounds = ["m16_magazine_remove"], MagInSounds = ["m16_magazine_insert"], SlideSounds = ["m16_handle_release"],
			ClipSize = 30, StartingAmmo = 120, Pellets = 1, Value = 3, PreferredSlot = 2, SlotOrder = 16,
			Rpm = 800f, ReloadTime = 2.0f, Damage = 28f, Range = 8000f, Force = 450f,
			SpreadBaseX = 0.5f, SpreadBaseY = 0.3f, SpreadGrowthX = 3.3f, SpreadGrowthY = 3.3f, SpreadRecovery = 0.26f,
			Automatic = true, Silenced = false,
		},
		new() {
			Key = "mk18holosight", Title = "MK18 (Holosight)", ModelPath = "models/rifle_MK18_Holosight", IconPath = "textures/weapon_rifle_icon",
			Category = "rifle", HoldType = "rifle", AmmoPath = "ammo/rifle.ammo",
			FireSounds = ["mk18_gunshot1", "mk18_gunshot2", "mk18_gunshot3"], DrySounds = ["m16_click1"], GrabSounds = ["m16_grab"],
			MagOutSounds = ["m16_magazine_remove"], MagInSounds = ["m16_magazine_insert"], SlideSounds = ["m16_handle_release"],
			ClipSize = 30, StartingAmmo = 120, Pellets = 1, Value = 3, PreferredSlot = 2, SlotOrder = 17,
			Rpm = 800f, ReloadTime = 2.0f, Damage = 28f, Range = 8000f, Force = 450f,
			SpreadBaseX = 0.5f, SpreadBaseY = 0.3f, SpreadGrowthX = 3.3f, SpreadGrowthY = 3.3f, SpreadRecovery = 0.26f,
			Automatic = true, Silenced = false,
		},
		new() {
			Key = "mk18ironsights", Title = "MK18 (Ironsights)", ModelPath = "models/rifle_MK18_Ironsights", IconPath = "textures/weapon_rifle_icon",
			Category = "rifle", HoldType = "rifle", AmmoPath = "ammo/rifle.ammo",
			FireSounds = ["mk18_gunshot1", "mk18_gunshot2", "mk18_gunshot3"], DrySounds = ["m16_click1"], GrabSounds = ["m16_grab"],
			MagOutSounds = ["m16_magazine_remove"], MagInSounds = ["m16_magazine_insert"], SlideSounds = ["m16_handle_release"],
			ClipSize = 30, StartingAmmo = 120, Pellets = 1, Value = 3, PreferredSlot = 2, SlotOrder = 18,
			Rpm = 800f, ReloadTime = 2.0f, Damage = 28f, Range = 8000f, Force = 450f,
			SpreadBaseX = 0.5f, SpreadBaseY = 0.3f, SpreadGrowthX = 3.3f, SpreadGrowthY = 3.3f, SpreadRecovery = 0.26f,
			Automatic = true, Silenced = false,
		},
		new() {
			Key = "mk18laserforegrip", Title = "MK18 (Laser Foregrip)", ModelPath = "models/rifle_MK18_LaserForegrip", IconPath = "textures/weapon_rifle_icon",
			Category = "rifle", HoldType = "rifle", AmmoPath = "ammo/rifle.ammo",
			FireSounds = ["mk18_gunshot1", "mk18_gunshot2", "mk18_gunshot3"], DrySounds = ["m16_click1"], GrabSounds = ["m16_grab"],
			MagOutSounds = ["m16_magazine_remove"], MagInSounds = ["m16_magazine_insert"], SlideSounds = ["m16_handle_release"],
			ClipSize = 30, StartingAmmo = 120, Pellets = 1, Value = 3, PreferredSlot = 2, SlotOrder = 19,
			Rpm = 800f, ReloadTime = 2.0f, Damage = 28f, Range = 8000f, Force = 450f,
			SpreadBaseX = 0.45f, SpreadBaseY = 0.28f, SpreadGrowthX = 3.1f, SpreadGrowthY = 3.1f, SpreadRecovery = 0.26f,
			Automatic = true, Silenced = false,
		},
		new() {
			Key = "mk18sabrelake", Title = "MK18 (Sabrelake)", ModelPath = "models/rifle_MK18_Sabrelake", IconPath = "textures/weapon_rifle_icon",
			Category = "rifle", HoldType = "rifle", AmmoPath = "ammo/rifle.ammo",
			FireSounds = ["mk18_gunshot1", "mk18_gunshot2", "mk18_gunshot3"], DrySounds = ["m16_click1"], GrabSounds = ["m16_grab"],
			MagOutSounds = ["m16_magazine_remove"], MagInSounds = ["m16_magazine_insert"], SlideSounds = ["m16_handle_release"],
			ClipSize = 30, StartingAmmo = 120, Pellets = 1, Value = 3, PreferredSlot = 2, SlotOrder = 20,
			Rpm = 950f, ReloadTime = 2.0f, Damage = 28f, Range = 8000f, Force = 450f,
			SpreadBaseX = 0.45f, SpreadBaseY = 0.28f, SpreadGrowthX = 3.1f, SpreadGrowthY = 3.1f, SpreadRecovery = 0.26f,
			Automatic = true, Silenced = false,
		},
		new() {
			Key = "m1garand", Title = "M1 Garand", ModelPath = "models/rifle_M1Garand", IconPath = "textures/weapon_rifle_icon",
			Category = "rifle", HoldType = "rifle", AmmoPath = "ammo/rifle.ammo",
			FireSounds = ["FIREARM_Shotgun_Model_01_Fire_Single_RR1_stereo", "FIREARM_Shotgun_Model_01_Fire_Single_RR2_stereo", "FIREARM_Shotgun_Model_01_Fire_Single_RR3_stereo"], DrySounds = ["m16_click1"], GrabSounds = ["m16_grab"],
			MagOutSounds = ["m16_shell_eject_slomo2"], MagInSounds = ["m16_grab"], SlideSounds = ["m16_handle_release"],
			ClipSize = 8, StartingAmmo = 32, Pellets = 1, Value = 3, PreferredSlot = 2, SlotOrder = 21,
			Rpm = 400f, ReloadTime = 2.0f, Damage = 45f, Range = 9000f, Force = 550f,
			SpreadBaseX = 0.45f, SpreadBaseY = 0.25f, SpreadGrowthX = 3.6f, SpreadGrowthY = 3.6f, SpreadRecovery = 0.28f,
			Automatic = false, Silenced = false,
		},
		new() {
			Key = "590a1", Title = "590A1", ModelPath = "models/shotgun_590A1", IconPath = "textures/weapon_shotgun_icon",
			Category = "shotgun", HoldType = "shotgun", AmmoPath = "ammo/shotgun.ammo",
			FireSounds = ["590A1_gunshot1", "590A1_gunshot2", "590A1_gunshot3"], DrySounds = ["m16_click1"], GrabSounds = ["m16_grab"],
			MagOutSounds = [], MagInSounds = ["DS_Shotgun_load_01", "DS_Shotgun_load_02", "DS_Shotgun_load_03"], SlideSounds = ["DS_Shotgun_RackForward_01", "DS_Shotgun_RackForward_02", "DS_Shotgun_RackForward_03"],
			ClipSize = 6, StartingAmmo = 24, Pellets = 8, Value = 3, PreferredSlot = 2, SlotOrder = 22,
			Rpm = 400f, ReloadTime = 2.2f, Damage = 12f, Range = 2500f, Force = 600f,
			SpreadBaseX = 4.2f, SpreadBaseY = 3.2f, SpreadGrowthX = 2.2f, SpreadGrowthY = 2.2f, SpreadRecovery = 0.32f,
			Automatic = false, Silenced = false,
		},
		new() {
			Key = "m870", Title = "M870", ModelPath = "models/shotgun_DuckSeason", IconPath = "textures/weapon_shotgun_icon",
			Category = "shotgun", HoldType = "shotgun", AmmoPath = "ammo/shotgun.ammo",
			FireSounds = ["DS_Shotgun_Blast_01", "DS_Shotgun_Blast_02", "DS_Shotgun_Blast_03"], DrySounds = ["m16_click1"], GrabSounds = ["m16_grab"],
			MagOutSounds = [], MagInSounds = ["DS_Shotgun_load_01", "DS_Shotgun_load_02", "DS_Shotgun_load_03"], SlideSounds = ["DS_Shotgun_RackForward_01", "DS_Shotgun_RackForward_02", "DS_Shotgun_RackForward_03"],
			ClipSize = 5, StartingAmmo = 20, Pellets = 8, Value = 3, PreferredSlot = 2, SlotOrder = 23,
			Rpm = 400f, ReloadTime = 2.2f, Damage = 12f, Range = 2500f, Force = 600f,
			SpreadBaseX = 4.5f, SpreadBaseY = 3.4f, SpreadGrowthX = 2.2f, SpreadGrowthY = 2.2f, SpreadRecovery = 0.32f,
			Automatic = false, Silenced = false,
		},
		new() {
			Key = "m4", Title = "M4", ModelPath = "models/shotgun_M4", IconPath = "textures/weapon_shotgun_icon",
			Category = "shotgun", HoldType = "shotgun", AmmoPath = "ammo/shotgun.ammo",
			FireSounds = ["M4_gunshot1", "M4_gunshot2", "M4_gunshot3"], DrySounds = ["m16_click1"], GrabSounds = ["m16_grab"],
			MagOutSounds = [], MagInSounds = ["DS_Shotgun_load_01", "DS_Shotgun_load_02", "DS_Shotgun_load_03"], SlideSounds = ["m16_handle_release"],
			ClipSize = 6, StartingAmmo = 24, Pellets = 8, Value = 3, PreferredSlot = 2, SlotOrder = 24,
			Rpm = 700f, ReloadTime = 2.0f, Damage = 11f, Range = 2500f, Force = 550f,
			SpreadBaseX = 4.0f, SpreadBaseY = 3.0f, SpreadGrowthX = 2.0f, SpreadGrowthY = 2.0f, SpreadRecovery = 0.3f,
			Automatic = false, Silenced = false,
		},
	];

	static readonly Dictionary<string, BonelabFirearmDef> byKey = All.ToDictionary( d => d.Key, StringComparer.OrdinalIgnoreCase );
	public static BonelabFirearmDef Get( string key ) => key is not null && byKey.TryGetValue( key, out var def ) ? def : null;
}
