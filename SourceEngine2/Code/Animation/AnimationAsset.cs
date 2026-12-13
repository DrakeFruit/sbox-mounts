using Sandbox.Animation;
using Sandbox.Mounting;

namespace SourceEngine2;

public abstract partial class GameMount
{
	sealed class AnimationAsset( Content content, string file ) : ResourceLoader<GameMount>
	{
		protected override object Load()
		{
			if ( content.Read( file ) is not { } bytes ) return null;

			return Type == ResourceType.AnimationSkeleton ? Skeleton.FromCompiled( Path, bytes, ResolveSkeleton )
				: Clip.FromCompiled( Path, bytes, ResolveSkeleton, ResolveClip );
		}

		Clip ResolveClip( string source ) =>
			Host.FindDependency( System.IO.Path.ChangeExtension( source, ".anim" ), ResourceType.AnimationClip ) is { } uri ? Clip.Load( uri ) : null;

		Skeleton ResolveSkeleton( string source ) =>
			Host.FindDependency( System.IO.Path.ChangeExtension( source, ".skel" ), ResourceType.AnimationSkeleton ) is { } uri ? Skeleton.Load( uri ) : null;
	}
}
