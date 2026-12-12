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

		Clip ResolveClip( string source ) => Resolve( source, ".anim" ) is { } uri ? Clip.Load( uri ) : null;
		Skeleton ResolveSkeleton( string source ) => Resolve( source, ".skel" ) is { } uri ? Skeleton.Load( uri ) : null;

		string Resolve( string source, string extension )
		{
			var path = System.IO.Path.ChangeExtension( source, extension );
			return Host.GetByPath( $"mount://{Host.Ident}/{path}" )?.Path;
		}
	}
}
