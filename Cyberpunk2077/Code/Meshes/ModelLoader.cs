namespace Cyberpunk2077;

internal sealed class ModelLoader( string depotPath ) : ResourceLoader<GameMount>
{
	protected override object Load() => Host.GetModel( depotPath );
}
