namespace Cyberpunk2077;

internal sealed class MaterialLoader( string depotPath ) : ResourceLoader<GameMount>
{
	protected override object Load() => Host.GetMaterial( depotPath );
}
