namespace Cyberpunk2077;

internal sealed class TextureLoader( string depotPath ) : ResourceLoader<GameMount>
{
	protected override object Load() => Host.GetTexture( depotPath );
}
