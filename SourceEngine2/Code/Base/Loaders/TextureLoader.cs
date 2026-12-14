using Sandbox.Mounting;

namespace SourceEngine2.Base;

sealed class TextureLoader( Content content, string file ) : ResourceLoader
{
	protected override object Load() => content.ReadTexture( Path, file );
}
