using Sandbox.Animation;
using Sandbox.Mounting;

namespace SourceEngine2;

public abstract partial class GameMount
{
	sealed class AnimationAsset( Content content, string file ) : ResourceLoader<GameMount>
	{
		bool loading;

		protected override object Load()
		{
			// A reference cycle can re-enter this loader before the mount caches its result.
			if ( loading || content.Read( file ) is not { } bytes ) return null;
			loading = true;
			try
			{
				return Type == ResourceType.AnimationSkeleton ? Skeleton.FromCompiled( Path, bytes, ResolveSkeleton )
					: Clip.FromCompiled( Path, bytes, ResolveSkeleton, ResolveClip );
			}
			finally { loading = false; }
		}

		Clip ResolveClip( string source ) =>
			Host.FindDependency( System.IO.Path.ChangeExtension( source, ".anim" ), ResourceType.AnimationClip ) is { } uri ? Clip.Load( uri ) : null;

		Skeleton ResolveSkeleton( string source ) =>
			Host.FindDependency( System.IO.Path.ChangeExtension( source, ".skel" ), ResourceType.AnimationSkeleton ) is { } uri ? Skeleton.Load( uri ) : null;
	}
}
