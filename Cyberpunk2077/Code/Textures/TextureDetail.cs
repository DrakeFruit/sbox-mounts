namespace Cyberpunk2077;

public static class TextureDetail
{
	// Applies to textures loaded from then on; already streamed textures keep theirs.
	[ConVar( "cp2077_texture_drop_mips", ConVarFlags.Saved, Min = 0, Max = 4, Help = "Mip levels left out of each Cyberpunk 2077 texture: 0 full resolution, 1 half, 2 quarter." )]
	public static int DroppedMips { get; set; } = 2;

	// Small textures keep at least this many texels on their shorter side.
	public const int MinSize = 64;
}
